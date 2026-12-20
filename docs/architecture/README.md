# Architecture

This page covers what the repository is for, how it is built and how it runs, and the rules a change has to keep. The topic pages go deeper:

| Page | Holds |
|---|---|
| [adapter.md](./adapter.md) | The matter.js adapter: process lifecycle, session plane and command lanes, storage, wire rules, events and subscriptions |
| [plugin.md](./plugin.md) | The in-process plugin: replicas, fabric store, commissioning, decommissioning, firmware updates, vendor packs |
| [bluetooth.md](./bluetooth.md) | The BLE radio seam: scanning, ESPHome and proxy transports, fault classification |
| [thread.md](./thread.md) | Thread sources, border-router clients and the sharing-code import |
| [camera-media-plane.md](./camera-media-plane.md), [camera-stream-allocation.md](./camera-stream-allocation.md) | How a Matter camera reaches the media plane and how a stream is allocated |
| [share-device-window.md](./share-device-window.md) | Opening a commissioning window so another ecosystem can pair a device |
| [action-flows.md](./action-flows.md) | Where a config-flow step's answers and state live |

Reference pages: [cluster mapping](../reference/matter-cluster-mapping.md) and [vendor packs](../reference/vendor-packs.md).

## Purpose and scope

This repository is the Matter integration for [Reeve](https://github.com/reeve-iot/reeve). It commissions Matter devices, keeps them subscribed, maps their clusters to Reeve's typed devices and sends commands back. It is a Matter controller and nothing else:

- It has no Thread radio and runs no border router. Thread devices are reached through the operator's own border router over IPv6.
- It has no Bluetooth radio. A factory-fresh device is commissioned through a radio on another machine: an ESP32 running ESPHome, or `reeve-ble-proxy` next to a USB dongle.
- It is not a Matter bridge and never advertises itself to other fabrics or over BLE.
- It manages one fabric per plugin instance.

The controller needs the host network for mDNS and IPv6, which is why it runs as a separate workload and why this repository releases independently of the Reeve application.

The repository depends only on the published Reeve contract packages (`Reeve.Adapters.Protocol`, `Reeve.PluginAbstractions`, `Reeve.Contracts`), never on the backend's internal projects. All communication with the backend rides the workload-gateway session plane, and there is no message broker. See the Reeve [plugin documentation](https://github.com/reeve-iot/reeve/blob/main/docs/architecture/plugins.md) for the host side.

## Building blocks

Three artifacts come out of the repository and are shipped independently:

| Artifact | Source | Ships as | Runs |
|---|---|---|---|
| Plugin | `src/Reeve.Plugins.Matter` (with `src/Reeve.Matter.Protocol`) | OCI artifact installed by the backend | In process in the backend, on every replica |
| Adapter | `src/Reeve.Adapters.Matter.Node` | `matter-adapter` container image (`node:26-slim`) | As a workload on the host network, one instance |
| BLE proxy | the same Node tree, entrypoint `src/bleProxyMain.ts` | `reeve-ble-proxy` container image | Operator-run, next to a Bluetooth dongle |

Supporting pieces:

- `src/Reeve.Matter.Protocol` holds every Matter wire message and frame kind. Matter messages belong here and never in the shared `Reeve.Adapters.Protocol` package.
- `src/Reeve.Adapters.Matter.Node/native/reeve-epskc` is a small C++ helper that reads a hub's Thread dataset with its one-time sharing code. It links against ot-commissioner at image build time.
- `reeve-plugin.json` is the plugin manifest: permissions, configuration parameters, the workload deployment (image, network, volumes) and the protocol range.
- `deploy/` holds standalone compose files for the adapter and the BLE proxy.
- `tests/` has one .NET test project per .NET source project. The adapter has unit and end-to-end suites of its own.

## Runtime model

```
 [Thread border router]   [BLE radio: ESPHome board or            [Wi-Fi / Ethernet
  (operator's, REST/SSH)   reeve-ble-proxy beside a dongle]         Matter devices]
            \                         |                              /
             \                        |                             /
           [matter-adapter workload: matter.js controller, host network, unprivileged]
                                      |
                  WS workload-gateway session plane (the only transport)
                                      |
           [Reeve backend: Reeve.Plugins.Matter on every replica]
                 - MatterKvStore persists the matter.js store in IObjectStorage
```

- The adapter is a separate workload because the controller stack owns process-wide state and a network identity, and needs the host's network. This is a topology choice, not a security boundary: adapter and plugin are equally trusted.
- The adapter holds no Matter identity. matter.js's whole key-value store (root CA key, fabric table, node operational certificates, per-node state) travels over the session plane and is persisted by the plugin as one object per plugin instance. Rebuilding or rescheduling the adapter never loses the fabric.
- The plugin object lives on every backend replica. The adapter session, and so all device traffic, lives on one replica, the holder. Every other replica builds its view from the frames the holder receives.
- The plugin sends commands to the adapter and gets correlated responses. The adapter pushes uncorrelated data streams to the plugin, and borrows the plugin's storage through a reverse RPC.
- Matter traffic to a Thread device is plain IPv6 from the adapter's host through the border router. The adapter reads the Thread dataset from its source only to put a new device on the network.

## Rules

These hold for every change.

1. Stay decoupled from the backend. Depend only on the published contract packages.
2. The adapter keeps no authoritative state on disk. Its volume is a cache, and anything that must survive goes through the plugin's storage.
3. The controller's identity is pinned. The node id, storage namespace, vendor id and admin subject never change without a data migration.
4. Never lose or fork the fabric. Saves are compare-and-swap on a generation, and an unreadable or corrupt store is never treated as empty.
5. Secrets stay in memory. The setup payload, passcode, Wi-Fi passphrase, Thread dataset (it embeds the network key), sharing code and KV store are never logged, echoed in an error or put in health metadata. Only a length or a presence flag may appear, and error text leaving the adapter is the message only, never a stack.
6. Absent is not null, and unknown is not zero. Optional values matter.js did not decode are omitted, never nulled. An unmapped enum ordinal yields null, never a guess. NaN and Infinity are refused.
7. 64-bit ids stay exact. Node ids and event numbers are 64-bit and JavaScript numbers round them, so inbound integers above 2^53 are quoted before parsing and outbound frames are written by a hand-written emitter that keeps bigints exact.
8. Presence requires substance. A null or `{}` answer is not a cluster. A failed read never removes a node or endpoint from a record, and a zero-cluster result keeps the last classification.
9. Fail closed where an error would advertise something wrong, and fail open where a wrong answer costs one refusal. A replica that cannot prove it holds the adapter session declares nothing to the media plane, but may still be asked whether a device can negotiate.
10. Refuse rare cases rather than building a fallback for input no real device sends.
11. A write that cannot land is fatal. The adapter exits with code 75 (`EX_TEMPFAIL`, retry-worthy) when it can no longer persist its store. A configuration error, such as an mDNS subnet that no interface holds, exits with 78, which an orchestrator treats as permanent. `reeve-ble-proxy` exits with 75 when the Bluetooth adapter it bound re-enumerates.
12. The adapter answers every command kind. Silence makes the plugin stop telling a dead node from a dead adapter and suppresses the unreachable-node backoff.
13. Destructive actions need an explicit operator choice. Firmware installs, revoking another party's commissioning window and factory-style resets are never implied by a failure code.

### Deadlines that must stay ordered

The plugin awaits an adapter command that the adapter bounds with its own deadline. The plugin's await has to outlast the adapter's, so a slow operation reads as the adapter's timeout and not as a dead adapter. The couplings cross both languages and are kept by hand:

| Operation | Adapter deadline | Plugin await | Why |
|---|---|---|---|
| Commission (setup code) | 180 s discovery deadline sent in the request | 210 s | The await must exceed the discovery deadline. The by-address path sends none, so the adapter's own 120 s default applies |
| Fabric reset | waits for a running pairing | 240 s (commission await + 30 s) | A pairing past the secure session cannot be stopped, so a reset must outwait it |
| Queued pairing | answers `busy` after 20 s in its lane | 210 s | The plugin's await starts when it sends, the adapter's deadline when the command starts |
| Firmware check | 120 s | 150 s | A slow ledger reads as the adapter's timeout |
| Ordinary command waiting for its node | a command that waited more than 10 s in its node's lane is refused and does not start; a started command is not bounded | read 15 s / write 12 s / invoke 30 s | A command the plugin has already abandoned must not run later |
| Camera offer | | 45 s | The ceiling on the direct path. A host-negotiated ingest is cut by the host's own budget first: 12 s by default, 14 s at most ([camera-media-plane.md](./camera-media-plane.md#budgets)) |
| Cluster read / invoke / write | | 15 s / 30 s / 12 s | Writes are short so a lost write fails fast instead of hanging a page |
| BLE proxy connect timeout | adapter request deadline 120 s | | The configured connect timeout is capped at 57.5 s, because one connect can spend it twice (hear the device again, then connect) |
| Storage RPC (adapter to plugin) | `Matter__KvRequestTimeoutMs`, 15 s | | A reply must always go out, because silence costs the adapter a full timeout |
| Decommission | 10 s to reach the device, then a local delete | 15 s when a device's last source is removed, 20 s in the Remove device action, 30 s for the bare command | The adapter gives up on an unreachable peer first and answers `remove_pending`, so the plugin reads that and not a timeout |
| Shutdown | 22 s of bounded steps | | Bootstrap 5, subscriptions 3, controller 5, BLE 1, final flush 5 and the Offline frame 3. Releasing peers and stopping the session client have no bound, so the orchestrator's stop grace has to exceed 22 s. The standalone compose file allows 45 s |
| Subscribe (first establish) | none for a peer with no route, 30 s until the subscription is live otherwise | | A peer matter.js has no session, address or reachable service for is refused at once, and a peer that does not go live in time, as `peer_unreachable`; after that the subscription is sustained and has no deadline |
| Subscription `maxInterval` | requested ceiling 300 s | freshness window `max(600 s, 2 x granted)` | The requested ceiling stays below the plugin's freshness floor, so a publisher that honours it always heartbeats in time |
| BLE link liveness | ping every 10 s, dead when the previous ping is still unanswered at the next one | | A silent link is dropped within 10 to 20 s |

When one number moves, the number it must outlast moves with it.

### Security considerations

Known limitations of the current design:

- The BLE proxy link is TLS by default on both ends: `reeve-ble-proxy` refuses to start without a certificate unless `REEVE_BLE_PROXY_TRANSPORT=plain`, and the adapter refuses a `ws://` endpoint, raising a Repair issue, unless `bleProxyTransport` is `plain`. The adapter verifies the proxy's certificate with `rejectUnauthorized: true` set explicitly, so `NODE_TLS_REJECT_UNAUTHORIZED` cannot turn the check off. With plain `ws://`, which both ends warn about at every start, the shared token and all GATT traffic, including the BTP frames that carry the PASE handshake, cross the LAN in clear text. The token is mandatory and compared in constant time.
- The adapter takes no Node.js options from its configuration. Its entrypoint clears `NODE_OPTIONS` and starts Node with one heap flag built from the integer `maxOldSpaceMb`, because `NODE_OPTIONS` can load code (`--require`, `--import`) or open a debugger (`--inspect`) before any adapter code runs.
- An empty `esphomeRadioKey` is accepted and leaves the ESPHome link unauthenticated, so anything that can reach the board's API port (6053 by default) can drive the radio and read every advertisement. The adapter warns once when it installs the radio, and each connection line shows `encryption: NONE`.
- The OTBR REST API has no authentication or TLS, serves the Thread network key and accepts writes. The adapter only issues `GET`, but the router itself is open to anything that reaches it. A header configured for a proxy source is sent in clear over `http://`.
- A `ws://` `REEVE_GATEWAY_URL` carries the workload token in clear. The host sets the URL, and the adapter accepts either scheme.
- The adapter asks every discovered border router for `GET /node/ba-id` on port 8081 about every ten minutes, whatever the Thread source, and no setting turns this off.
- `MATTER_ATTESTATION_MODE` defaults to `test`, which accepts any device attestation certificate. `production` checks the PAA trust store, chain and revocation through the DCL and needs outbound access.
- When the replica serving a sharing-code poll does not hold the adapter session, the host's command path stores the read request (the code), the response (the dataset) and the follow-up set-network request (the dataset) in plain text. Completed rows live up to 24 hours, pending rows longer, and the data ends up in backups.
- A commissioning window's admin is identified by fabric, not by flow. A window another Reeve operator opened on the same device is closed without asking, and the closure is disclosed and audited.
- `reeve-ble-proxy` runs as root with `NET_RAW`, `NET_ADMIN` and host networking, because raw HCI needs them.
- matter.js logs fabric secrets at debug level. The adapter redacts them with a log bridge, caps the level and drops lines that mention known secret keys, but use `debug` for one commissioning only.

## Glossary

| Term | Meaning |
|---|---|
| Fabric | A Matter trust domain with its own root CA. Reeve is the single controller of one fabric per plugin instance |
| Node id | A device's 64-bit id on the fabric |
| PASE / CASE | The passcode-authenticated session used to commission a device, and the certificate-authenticated session used afterwards |
| BTP | The Bluetooth Transport Protocol Matter runs over GATT during commissioning |
| ICD, SIT, LIT | Intermittently connected (sleepy) device, with a short or long idle time. A LIT device is reachable at its Check-In |
| Holder / owner | The backend replica that holds the adapter session |
| OTBR | OpenThread Border Router (ot-br-posix) |
| ECM | The Enhanced Commissioning Method, used to open a commissioning window on a commissioned device |
| Vendor pack | Data that teaches the plugin a manufacturer's own clusters |
