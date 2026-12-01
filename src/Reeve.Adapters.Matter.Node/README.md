# Reeve Matter adapter

The `matter-adapter` workload: a Matter controller built on matter.js, with Thread reached through your own border router, speaking the workload-gateway session plane to the Reeve Matter plugin. It runs unprivileged as uid 1000 and opens no radio. The [architecture documentation](../../docs/architecture/adapter.md) describes the session plane, lanes, storage and wire rules in detail.

## What it does

- Loads its bootstrap config and refuses to start, by variable name, when the gateway URL or the workload token is missing, before it runs any matter.js code.
- Connects to the workload gateway through `@reeve-iot/workload-client`, which owns HELLO, heartbeat, ack and de-duplication, backoff with jitter and snapshot-on-reconnect. After every (re)connect it pushes an empty snapshot, which clears stale backend state.
- Hydrates matter.js's storage from the plugin over a reverse KV RPC and commits it back whole-store on a 1 s debounce.
- Serves all 24 Matter command kinds against a live matter.js controller node.
- Heartbeats health every 30 s as `adapterType: "matter"`: `Online` once storage is hydrated and every kind is registered, otherwise `Degraded` with the most severe reason.
- Uses the one Thread source that `MATTER_THREAD_SOURCE` names, and reads only that source's settings:
  - `borderRouter`: your border router's REST API (`MATTER_THREAD_BORDER_ROUTER_URL`, over `http://` or `https://`);
  - `borderRouterProxy`: the same REST API behind a reverse proxy that checks one header (`MATTER_THREAD_PROXY_URL`, `MATTER_THREAD_PROXY_HEADER_NAME`, `MATTER_THREAD_PROXY_HEADER_VALUE`);
  - `borderRouterSsh`: `ot-ctl` over SSH with a pinned host key (`MATTER_THREAD_SSH_HOST`, `_PORT`, `_USER`, `_KEY`, `_HOST_KEY`);
  - `dataset`: a pasted operational dataset (`MATTER_THREAD_DATASET`);
  - `none`: a plugin may still set an in-memory `imported` source through `matter.thread.set-network`, otherwise `matter.thread.get-dataset` answers `thread_disabled`. The imported network is lost when the adapter restarts, and the plugin sends it again.

  The adapter runs no border router and forms no network.
- Publishes a Thread status heartbeat every 30 s for every source, including `none`: the source, the transport, whether it is usable and why not, and for a border router the role, network name and router count, and over SSH also the version and the child count. It never includes the operational dataset, which carries the network key and is read on demand only, by `matter.thread.get-dataset` and by a Thread commissioning.
- Applies `REEVE_TRUSTED_CA_CERTIFICATES` to Node's default roots first in `main`, before the gateway or any other TLS connection. Put private border-router or BLE proxy CA roots in the host's `Tls__TrustedCaCertificates`, restart the host, then redeploy the adapter.
- Refuses a Thread-only device at the network stage of a BLE commissioning when the source has no dataset to give, with `thread_dataset_unavailable` and the remedies. It refuses a Bluetooth-only device at once, with `ble_radio_not_powered`, when the `reeve-ble-proxy` host's radio is definitively unusable.
- Reaches a BLE radio only over the network: an ESP32 running ESPHome or `reeve-ble-proxy` next to a dongle, as `MATTER_BLE_SOURCE` names (`esphome`, `bleProxy`). `none` installs no BLE central. `src/bleProxyMain.ts` is the proxy's entrypoint, built into its own image.
- Pushes the uncorrelated streams: cluster events on live subscriptions, and ICD check-ins (a sleepy device saying it is briefly awake), which the plugin uses as the moment to re-establish a subscription.

The adapter answers every command kind, including the ones it cannot serve. The plugin keys its command-plane-down guard on whether the plane replies at all, and silence would stop it telling a dead node from a dead adapter and suppress the unreachable-node backoff.

An unusable Thread source is not fatal. The adapter still serves every operation over Wi-Fi and Ethernet, and over Thread for devices already on the mesh, which are reached over IPv6 through your border router. The failure is reported in the heartbeat.

## Layout

| Path | What |
|---|---|
| `src/config.ts` | bootstrap and `Matter__*` environment |
| `src/main.ts` | wiring, health cadence, storage bootstrap, Thread heartbeat, signal handling |
| `src/protocol/matterSessionFrames.ts` | the TypeScript twin of `MatterAdapterSessionFrames`: command, data and reverse kinds |
| `src/session/` | snapshot and command dispatch (`MatterSessionOwner`), the transport with its inbound interceptor, the long-command lanes, the health message |
| `src/storage/` | the reverse storage RPC client and `ReeveKvStorageDriver`, matter.js's `StorageDriver` over the RPC |
| `src/matter/` | the matter.js `Environment` (driver registration, pinned namespace, redacting log bridge), the controller, the sharing-code source, the Thread-gate commissioning flow |
| `src/thread/` | the Thread source and its border-router clients (REST, proxy, SSH, HTTPS), `ot-ctl` output parsing, dataset validation, the sharing-code read, the heartbeat payload |
| `src/ble/`, `src/esphome/` | the BLE radio seam, the ESPHome client and the proxy server and link |
| `src/bleProxyMain.ts` | the `reeve-ble-proxy` entrypoint |
| `entrypoint.sh`, `src/nodeFlagsMain.ts`, `src/nodeHeap.ts` | the adapter image's entrypoint, which clears `NODE_OPTIONS` and starts Node with the one heap flag `maxOldSpaceMb` decides |
| `native/reeve-epskc/` | the C++ helper that reads a hub's dataset with its sharing code |
| `test/` | unit tests and, under `test/e2e/`, end-to-end tests |

## Building and testing

The adapter needs Node 26 or newer (`engines.node` in `package.json`; the images use `node:26-slim`), and a C++ toolchain to build the BLE proxy's `noble` dependency. Every environment variable the adapter reads is listed in [the configuration reference](../../docs/operations/configuration.md), and the proxy's `REEVE_BLE_PROXY_*` variables in [Bluetooth commissioning](../../docs/operations/bluetooth.md).

```bash
npm ci
npm run build
npm run typecheck
npm test            # unit suite, then the e2e suite
npm run bundle      # bundle/main.mjs, the file the image runs
```

The image runs `node main.mjs`: the adapter and its dependencies bundled into one ESM file by rolldown, so Node holds one module record instead of one per matter.js file. Only `ssh2`, which the `borderRouterSsh` source loads on first use, stays in `node_modules` beside it. Tests run against `dist/`, and `MATTER_E2E_ENTRY=bundle/main.mjs` runs `test/e2e/process.e2e.test.ts` against the bundle.

The e2e tests drive real matter.js nodes over real mDNS. A commissioning is slow, so it belongs in a hook rather than a test body, and a suite that only reads, writes or subscribes shares one commissioned pair built on first use. A test whose pass depends on machine speed runs only with `REEVE_RUN_PERFORMANCE_TESTS=1`.

## Version pins

- `@reeve-iot/workload-client` is pinned exactly. It is the TypeScript port of the `Reeve.Adapters.Protocol` session client, and both ends of the session wire must speak the same protocol build. The npm client's receive loop awaits the owner's command handler, which is why the adapter takes slow commands off the loop (see [the session plane](../../docs/architecture/adapter.md#the-session-plane)). `test/e2e/inboundSerialization.e2e.test.ts` pins that behaviour.
- `@matter/*` is pinned to one exact version. Behaviour recorded in the architecture documentation was verified against that version, and a range would quietly invalidate it.

## Storage: the fabric lives in the plugin

The adapter has no `IObjectStorage`, which exists only in the plugin process, and matter.js's file driver would make the fabric a property of a volume the default deployment does not mount, giving a new fabric on every restart. So the adapter borrows the plugin's storage over the session plane:

| Piece | What |
|---|---|
| `src/storage/MatterKvRpc.ts` | the request as a DATA frame, the reply as a COMMAND, correlated by a request id inside the payload |
| `src/storage/ReeveKvStorageDriver.ts` | a `StorageDriver` over `MemoryStorageDriver`: one object, whole store, 1 s debounce |
| `src/matter/environment.ts` | the `Environment`, the driver registration, the pinned namespace and the redacting log bridge |
| `MatterKvStore.cs` (plugin) | the object, written `Sensitive: true` |

Reads never touch the network and are served from the in-memory copy. The wire sees one load at start, one save per burst of writes that changes what the plugin holds, and, while nothing waits to be saved, a `check` every five minutes that writes nothing.

Split brain is detected, not prevented. `IObjectStorage` is last-write-wins with no ETag, so there is no compare-and-swap to build a lock from. Every save names the generation it expects and the process that makes it. A conflict from a different writer stops the adapter (exit 75, `EX_TEMPFAIL`), and a conflict whose stored writer id is the adapter's own is a save that landed with a lost reply and is adopted.

## One slow handler stalls the inbound plane

A command handler parked on a promise delays every command behind it, and responses come back in arrival order. Heartbeats and outbound DATA are unaffected, so the gateway does not declare the adapter dead, but one unreachable node's operation can serialise every other device's. For ordinary operations that is latency, so slow commands run in lanes.

For the storage RPC it would be a deadlock, because a handler that awaits a storage write is awaiting a frame that only the blocked loop can deliver, and matter.js writes storage in the middle of commissioning. `CapturingTransport` therefore runs an eager pump that drains the socket independently of the session client's consumer, and `MatterKvRpc` consumes its replies there. Wrapping `transport.receive()` does not work, because `receive()` is pull-based and the blocked receive loop is its only caller. `test/e2e/kvStorage.e2e.test.ts` reproduces the deadlock. Any new adapter-to-plugin RPC uses `CapturingTransportFactory.setInboundInterceptor`, and its reply kind goes in `ReverseCommandKinds`, never in the handler list.

## matter.js behaviour the code works around

- The adapter sets `mdns.networkInterface` from `mdnsScope`: `interface` with `mdnsInterface`, or `subnet` with `mdnsSubnet`, which is resolved at startup to the first host interface holding an address in the subnet, and the adapter refuses to start when none does. With `all` it leaves the setting unset. See the configuration reference.
- The publisher grants a subscription's maximum interval, which can differ from the 300 s the plugin requests. The plugin handles it: the granted interval comes back on `matterSubscriptionEstablished`, and the freshness window is `max(600 s, 2 x granted)` per node.
- `keepaliveReceived` is not reachable under `autoSubscribe`, because `NetworkClient` overwrites `updated`, `keepaliveReceived` and `closed` after spreading the caller's request. `subscriptionAlive` is the only liveness signal.
- A device reporting Matter 1.3.0 is below matter.js's hard 1.4.0 LIT floor, so `litSupported()` is false and ICD registration needs an explicit `register({ allowMultiAdmin: true })`.

## Secrets

`REEVE_WORKLOAD_TOKEN`, Matter pairing codes and the Thread operational dataset (which embeds the network key) must never be logged, echoed into an error message or placed in a health `metadata` value, because `metadata` is shown in the admin UI. `MatterSessionOwner` forwards only `error.message` from a faulting handler, never a stack, because a stack can quote its input.
