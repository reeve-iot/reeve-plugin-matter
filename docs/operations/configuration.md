# Configuration reference

Every setting the adapter reads, with its default and its effect, and the plugin's own two settings. The BLE proxy's settings are
in [bluetooth.md](./bluetooth.md#reeve-ble-proxy-the-radio-stays-where-it-is).

## Plugin settings

| Setting | Default | Effect |
|---|---|---|
| Adapter Instance ID | `default` | A diagnostic label that appears in the adapter's health and watchdog messages. Leave it alone: commands always route to the plugin's `matter-adapter` workload |
| Vendor pack sources | empty | One vendor pack manifest URL per line, `http://` or `https://`; lines starting with `#` are ignored. Sensitive, so the edit form hides the list and an edit must submit all of it. Needs the optional `http.outbound` permission |

A vendor pack is a data file that teaches the plugin a manufacturer's own clusters. Nothing vendor-specific ships in the plugin and
no source is configured by default. You serve a pack from any web server you control, as a `pack.json` and its ZAP files at a URL
the backend can reach. The plugin fetches every source once a day, and again on the *Refresh vendor packs* instance action; only
`pack.json` is fetched conditionally, by its ETag, so bump its `version` whenever any file of the pack changes. The format, the
rules a pack must follow and how to debug one are in the [vendor pack reference](../reference/vendor-packs.md).

## Workload parameters

The backend renders the adapter from the plugin manifest, `reeve-plugin.json`. Each parameter in the install wizard and the
parameter edit form maps to exactly one environment variable. The host supplies a few more, and the
[internal settings](#internal-settings) below are tunables.

`threadSource`, `mdnsScope` and `bluetoothSource` are switches: the forms show them as radio groups and show only the section the selected
value reveals. A value in a hidden section is kept and still delivered, and the adapter ignores it. Only the selected option's parameters
are read and validated.

| Parameter | Environment variable | Default | Effect |
|---|---|---|---|
| `threadSource` | `MATTER_THREAD_SOURCE` | `none` | Which Thread source the adapter uses: `none` (labelled "None / External hub": a hub's border router forms the network and Reeve imports it with the hub's sharing code), `dataset`, `borderRouter`, `borderRouterProxy` or `borderRouterSsh`. With any source but `none` the plugin offers neither the sharing-code import nor Forget; a stored import stays dormant until `none` returns. See [thread.md](./thread.md#thread-sources). |
| `threadDataset` | `MATTER_THREAD_DATASET` | empty | A pasted active operational dataset, in hex. Secret. Read when the source is `dataset`. |
| `threadBorderRouterUrl` | `MATTER_THREAD_BORDER_ROUTER_URL` | empty | `http://` or `https://` address of the border router's REST API. Read when the source is `borderRouter`. |
| `threadBorderRouterProxyUrl` | `MATTER_THREAD_PROXY_URL` | empty | `http://` or `https://` address of an authenticating reverse proxy in front of the REST API, with an optional path prefix. Read when the source is `borderRouterProxy`. |
| `threadBorderRouterProxyHeaderName` | `MATTER_THREAD_PROXY_HEADER_NAME` | `Authorization` | The one header the proxy checks. An RFC 9110 token, and not `Host`, `Accept`, `Content-Length`, `Transfer-Encoding`, `Connection`, `Upgrade`, `TE`, `Keep-Alive` or `Proxy-Connection`; otherwise the source is reported unusable. |
| `threadBorderRouterProxyHeaderValue` | `MATTER_THREAD_PROXY_HEADER_VALUE` | empty | Its value, sent as given on every request, untrimmed; an `http://` address sends it in clear. Secret. Empty, or containing anything but a tab and printable ASCII, is refused. Never logged, reported or put in an error. |
| `threadBorderRouterSshHost` | `MATTER_THREAD_SSH_HOST` | empty | Host name or IP address of the border router's machine. Read when the source is `borderRouterSsh`; empty makes the source unusable. |
| `threadBorderRouterSshPort` | `MATTER_THREAD_SSH_PORT` | `22` | The SSH port. |
| `threadBorderRouterSshUser` | `MATTER_THREAD_SSH_USER` | empty | The dedicated user whose `authorized_keys` entry forces the read-only wrapper. |
| `threadBorderRouterSshPrivateKey` | `MATTER_THREAD_SSH_KEY` | empty | An unencrypted private key, ed25519 recommended. Secret. A key whose line breaks a one-line input dropped is rebuilt. Encrypted or not a key: the source is unusable. |
| `threadBorderRouterSshHostKey` | `MATTER_THREAD_SSH_HOST_KEY` | empty | The pinned host-key fingerprint, `SHA256:<base64>` as `ssh-keygen -lf` prints it. Required: missing or malformed makes the source unusable. The adapter never trusts a host key on first use. See [thread.md](./thread.md#ot-ctl-over-ssh). |
| `mdnsScope` | `MATTER_MDNS_SCOPE` | `all` | Where devices are discovered: `all` (every interface), `interface` or `subnet`. Choose one on a multi-NIC or VLAN host. See [mDNS scope](#mdns-scope). |
| `mdnsInterface` | `Matter__MdnsNetworkInterface` | empty | The interface devices are discovered on, for example `eth0`. Required when the scope is `interface`. |
| `mdnsSubnet` | `Matter__MdnsNetworkSubnet` | empty | An IPv4 or IPv6 CIDR choosing the mDNS interface. Required when the scope is `subnet`. |
| `bluetoothSource` | `MATTER_BLE_SOURCE` | `none` | Which radio commissions factory-fresh devices: `none`, `bleProxy` or `esphome`. A selected radio without its address refuses to boot. See [bluetooth.md](./bluetooth.md). |
| `bleProxyEndpoint` | `MATTER_BLE_PROXY_ENDPOINT` | empty | `wss://` (or, with `bleProxyTransport` = `plain`, `ws://`) address of a `reeve-ble-proxy`. Required when the source is `bleProxy`; anything that is not a `ws://` or `wss://` URL refuses to boot. See [bluetooth.md](./bluetooth.md#security). |
| `bleProxyTransport` | `MATTER_BLE_PROXY_TRANSPORT` | `tls` | `tls` dials only `wss://` and checks the proxy's certificate against the system roots and the [host's trusted CA list](#tls-trust); nothing turns that check off. A `ws://` address, loopback included, is then not dialled: the adapter runs without a BLE radio and Repair shows why. `plain` is the explicit decision to allow `ws://`; the adapter dials it and warns at every start, and a `wss://` address is still dialled with TLS. Read only when the source is `bleProxy`: `tls` or `plain`, in any case; empty is `tls`, anything else refuses to boot. Replaces `bleProxyRequireTls` of release 1.x, which is no longer read. |
| `bleProxyToken` | `MATTER_BLE_PROXY_TOKEN` | empty | The proxy's shared secret, at least 32 characters. Required when the source is `bleProxy`. Generate it with `openssl rand -hex 32`. |
| `esphomeRadioHost` | `MATTER_BLE_ESPHOME_HOST` | empty | `host` or `host:port` of an ESP32 running ESPHome; the port defaults to `6053`. Required when the source is `esphome`. |
| `esphomeRadioKey` | `MATTER_BLE_ESPHOME_KEY` | empty | The board's own `api: encryption: key:`, copied verbatim. It is the firmware's key, not a Reeve credential. Empty is accepted and leaves the link unauthenticated; the adapter warns once at start and logs `encryption: NONE` on every connection. A key that is not 32 bytes of base64 refuses to boot. |
| `attestationMode` | `MATTER_ATTESTATION_MODE` | `test` | `test` accepts any device attestation certificate, so uncertified and DIY devices commission. `production` fails closed: PAA trust store, chain and revocation are checked, and the hub needs outbound access. Applies at commissioning only. Case-insensitive; anything else refuses to boot. |
| `captureReadPayloads` | `MATTER_CAPTURE_READ_PAYLOADS` | `false` | Diagnostic. See [Read-payload capture](#read-payload-capture). Anything but `true`, `false`, `1` or `0` refuses to boot. |
| `matterLogLevel` | `MATTER_LOG_LEVEL` | `notice` | `debug`, `info`, `notice`, `warn`, `error` or `fatal`. See [Logging](#logging). Anything else refuses to boot. |
| `maxOldSpaceMb` | `MATTER_MAX_OLD_SPACE_MB` | `0` | The size of V8's old space in MiB, from 128 to 8192. `0` makes it a third of the container memory limit (`--max-old-space-size-percentage=33`). Anything else refuses to boot (exit code 78). The image's entrypoint builds the one Node.js flag from it; see [Node.js options](#nodejs-options). |
| `nodeOptions` | `MATTER_LEGACY_NODE_OPTIONS` | empty | No longer used: nothing in it reaches Node.js. Kept so that a 1.x value can be carried over. Exactly `--max-old-space-size=N` with N from 128 to 8192 is used as the heap size while `maxOldSpaceMb` is `0`, with a warning; the 1.x default `--max-old-space-size-percentage=33` is accepted silently; anything else is ignored with a warning that names the options but not their values. Clear it. A later release removes it. |
| `softwareUpdateCheck` | `MATTER_SOFTWARE_UPDATE_CHECK` | `automatic` | `automatic` or `off`. Governs the periodic query to the CSA ledger. `off` stops all background ledger traffic; the per-device check in the "Update device firmware" flow still asks on demand. Anything else refuses to boot, so a typo cannot leave a metered link believed quiet. |
| `nodeSelector` | none | none | Pins the single replica to a node. Needed when only one node sits on the network the Matter devices are on. |

## Supplied by the host

| Variable | Effect |
|---|---|
| `REEVE_GATEWAY_URL` | The backend's workload-gateway WebSocket endpoint, `ws://<backend>/ws/workloads/<instance id>`. A missing value refuses to start, naming the variable |
| `REEVE_WORKLOAD_TOKEN` | The per-instance session token. A missing value refuses to start, naming the variable |
| `REEVE_INSTANCE_ID`, `REEVE_SPEC_HASH` | Identity echoed in the session handshake |
| `REEVE_API_SCHEMA` | The plugin-adapter pair contract the backend expects, passed through in the handshake |
| `REEVE_TRUSTED_CA_CERTIFICATES` | The host's trusted CA list. See [TLS trust](#tls-trust) |

## Internal settings

Tunables with safe defaults. They are not workload parameters; set them only on a standalone deployment or when diagnosing.

| Variable | Default | Effect |
|---|---|---|
| `REEVE_APP_VERSION` | `0.0.0` | The adapter's version, echoed in the session handshake. The image build sets it from its `APP_VERSION` build argument |
| `Matter__StoragePath` | `/var/lib/reeve-matter-ota` | Where matter.js keeps blobs and downloaded firmware images. The free-space figure of a firmware check is measured here. If the path cannot be created or written, the adapter falls back to an ephemeral directory with a warning; downloaded images then do not survive a restart, and nothing else is affected |
| `Matter__ControllerPort` | `5550` | The controller's UDP port. It shares the host's network namespace with real devices, so it must not collide with one. `0` picks an ephemeral port |
| `Matter__HealthIntervalMs` | `30000` | Health heartbeat interval, at least 1000. Must equal `deployment.workloads[0].health.heartbeatSeconds` in `reeve-plugin.json` |
| `Matter__NodeReachabilityIntervalMs` | `30000` | How often node reachability is pushed to the plugin, at least 1000 |
| `Matter__KvRequestTimeoutMs` | `15000` | How long the adapter waits for the plugin to answer a storage request, at least 100 |
| `Matter__ThreadStatusIntervalSeconds` | `30` | Thread status heartbeat interval, at least 1 |

## mDNS scope

- `all` announces and browses on every interface. On a host with a VPN or container interfaces matter.js logs a system error on each one
  that cannot multicast; that is noise, but on a multi-NIC or VLAN host choose an interface.
- `interface` uses the named interface.
- `subnet` uses the first non-loopback interface, in host order, with an address of the subnet's family inside the CIDR. The `adapter
  started` log line names the interface it chose. A subnet that matches no interface refuses to start (exit code 78, a permanent error) rather than falling
  back to every interface. A malformed CIDR, or one with a zone id, is refused.

Thread devices are found through the mDNS records their border router publishes, so the chosen interface must be one the border router is
on. See [thread.md](./thread.md#mdns-interface).

## TLS trust

An `https://` border router or a `wss://` BLE proxy certificate is validated against the system roots plus the host's trusted CA list
(the Reeve host setting `Tls__TrustedCaCertificates`, delivered to the adapter as `REEVE_TRUSTED_CA_CERTIFICATES`). An untrusted, expired or wrong-host certificate
shows as an issue in Repair, kept apart from "unreachable". A dismissed certificate issue is raised again after the session rebinds while
the certificate is still not trusted.

The setting is described in [Reeve's workloads reference](https://github.com/reeve-iot/reeve/blob/main/docs/reference/workloads.md). A changed list does not reach a running adapter. After a change, restart the host, then redeploy the adapter (on the Manual workload
provider, render the artifacts again and deploy them).

## Logging

`notice` is the default. `info` is the benign diagnostic level: command start and success lines are emitted at info or debug, while failures
and commands taking at least five seconds are warnings.

Use `debug` for one commissioning only. matter.js logs fabric secrets at debug; the adapter caps the level of the bridged log, redacts
commissioning errors and drops lines that name a known secret key, but the commissioning options are still dumped.

## Read-payload capture

`captureReadPayloads=true` writes real device state into the adapter log: each cluster/attribute pair once per adapter start, raw and
normalised, so the value decoder can be regression-tested against real devices. While on, it keeps one sample per attribute and at most
200 samples per start, elides values over 512 characters to their length, and never captures OperationalCredentials, NetworkCommissioning
or ICD Management. It still says which lights are on and what the thermostat is set to, so do not leave it enabled.

## Node.js options

The adapter takes no Node.js options from its configuration. Node applies `NODE_OPTIONS` before any adapter code runs, and
options such as `--require`, `--import`, `--eval` and `--inspect` run code or open a debugger on the host network, so a
parameter that reached them would let whoever can edit the workload run code in the adapter. The image starts through
`/app/entrypoint.sh`, which clears `NODE_OPTIONS`, turns `maxOldSpaceMb` into exactly one flag, `--max-old-space-size=<MiB>` or
`--max-old-space-size-percentage=33`, checks that it is that flag, and starts `node` with it. The `adapter started` log line
reports it as `heapFlag`, next to `heapSizeLimitMiB`.

## Heap snapshots

Heap-snapshot flags can no longer be set through the plugin. To take a snapshot, run the adapter from
`deploy/docker-compose.matter.yml` or another standalone deployment you control, raise its memory limit to about 1.5 GiB, and
override the entrypoint so that `node` itself gets the flags, for example
`docker run --entrypoint node ... matter-adapter:<version> --heapsnapshot-near-heap-limit=1 --diagnostic-dir=/tmp --max-old-space-size=256 main.mjs`.
Pin old space, because the 33% default scales with the raised limit and the snapshot can be OOM-killed mid-write.
`--heapsnapshot-signal=SIGUSR2` takes one on demand. `/tmp` is the container's writable layer, so copy the snapshot out promptly
with `docker cp`. Never add `--inspect`: the adapter runs on the host network, so `--inspect=0.0.0.0` exposes an
unauthenticated debugger.

## Standalone compose

`deploy/docker-compose.matter.yml` builds the same image from the checkout and runs it outside the backend's workload rendering, for development. It passes these
variables, each read from the shell environment with the default shown:

| Variable | Default | Effect |
|---|---|---|
| `REEVE_GATEWAY_URL` | `ws://localhost:8080/ws/workloads/matter-1` | The backend's workload-gateway endpoint |
| `REEVE_WORKLOAD_TOKEN` | empty | Per-instance session token |
| `REEVE_SPEC_HASH` | empty | Spec hash echoed in the handshake |
| `REEVE_INSTANCE_ID` | `matter-1` | Instance id |
| `MATTER_THREAD_SOURCE` | `none` | `none`, `dataset`, `borderRouter`, `borderRouterProxy` or `borderRouterSsh` |
| `MATTER_THREAD_BORDER_ROUTER_URL` | empty | The border router's REST address, read when the source is `borderRouter` |
| `MATTER_THREAD_DATASET` | empty | A pasted active dataset, read when the source is `dataset` |
| `MATTER_MDNS_SCOPE` | `all` | `all`, `interface` or `subnet` |
| `MATTER_MDNS_INTERFACE` | empty | Passed as `Matter__MdnsNetworkInterface` |
| `MATTER_MDNS_SUBNET` | empty | Passed as `Matter__MdnsNetworkSubnet` |
| `MATTER_VERSION` | `dev` | Tag the built image gets and the version stamped into it, `matter-adapter:<version>` |

For the other Thread sources or for Bluetooth, add the variables from the [parameter table](#workload-parameters) to the service's
`environment:`. The service caps itself at 768 MB and 0.5 CPU; a plugin-installed adapter uses the budget declared in `reeve-plugin.json`
instead.
