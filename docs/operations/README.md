# Operations

How to install, configure, upgrade and back up the Matter integration. Known problems and their fixes are in the [FAQ](../faq.md).

| Page | Holds |
|---|---|
| [configuration.md](./configuration.md) | Every workload parameter and adapter setting, with default and effect; the standalone compose variables |
| [thread.md](./thread.md) | Thread through your own border router: host settings, the Thread sources, the status view, the mDNS interface |
| [bluetooth.md](./bluetooth.md) | Commissioning factory-fresh devices over Bluetooth through an ESPHome board or `reeve-ble-proxy` |
| [issues-and-metrics.md](./issues-and-metrics.md) | The Repair issues the plugin raises, and the metrics it exports |
| [upgrading.md](./upgrading.md) | Host floors, rolling updates |
| [backup-and-restore.md](./backup-and-restore.md) | What holds the fabric, what to back up and how to rehearse a restore |

## What gets installed

| Piece | How it is installed | Where it runs |
|---|---|---|
| The plugin | Through the backend, from its OCI reference `ghcr.io/reeve-iot/reeve-plugin-matter` | In process in the backend, on every replica |
| The `matter-adapter` workload | Rendered by the backend from the plugin manifest when the plugin is installed | One instance on the host network |
| `reeve-ble-proxy` | By you, from `ghcr.io/reeve-iot/reeve-plugin-matter/reeve-ble-proxy`, only when commissioning over Bluetooth with a USB dongle | On the machine that physically holds the dongle |

## Requirements

- A Reeve host that supports SDK 1.13.0. A backend that does not refuses the plugin at preflight, see [upgrading.md](./upgrading.md#host-floor).
- The plugin's `storage` permission is required, because the fabric and the adapter's whole matter.js store live in the plugin's
  object storage. Without it the plugin reports an actionable health message and the adapter is answered `storage_unavailable`. The adapter
  retries a failed load every 10 s, and stops with exit code 75 when a save or check gets it. `workloads.deploy` and `workloads.command` are required too. `cache` is optional: without it
  session health, the commission-command marker and the sharing-code marker fall back to object storage, and replicas that do not
  hold the adapter session see the owner's observations less promptly. `http.outbound` is optional and only vendor packs use it.
- A workload provider that supports host networking with multicast. The manifest requests `hostNetwork` with mDNS and IPv6, the
  `multicast` host requirement and `privileges.fsGroup: 1000`. The adapter runs as uid 1000 with no capability, no device and no
  root, on `linux/amd64` or `linux/arm64`.
- For Thread devices: a Thread border router of your own, and a host that accepts its IPv6 routes. See [thread.md](./thread.md).
- For factory-fresh devices that commission over Bluetooth: an ESP32 running ESPHome 2026.6 or newer, or a Linux machine with a
  Bluetooth dongle for `reeve-ble-proxy`. Without either, pair the device from a phone or another hub and share it to Reeve.
- For `attestationMode=production`: outbound access to the CSA distributed compliance ledger. Firmware update discovery needs the
  same.

## Install

1. Install the plugin from its OCI reference in the backend, or from the plugin marketplace. Grant `storage`; grant `cache` where
   the host offers it.
2. Accept the workload's privileges (`fsGroup`) when asked.
3. In the install wizard choose the Thread source, the Bluetooth radio and the mDNS scope. Each switch shows only the settings of
   the option it selects; the defaults (`none`, `none`, `all`) give a Wi-Fi and Ethernet controller that discovers on every
   interface.
4. On a multi-node cluster, set `nodeSelector` if only one node sits on the network the Matter devices are on.
5. Commission a device with the plugin's pairing action, using its QR or manual code.

The adapter's one volume, `ota-images` at `/var/lib/reeve-matter-ota`, is a cache: it holds matter.js's own blobs and downloaded
firmware images, and losing it costs only re-downloads. The `fsGroup` privilege makes a fresh volume writable by the adapter's
group.

### Standalone adapter

For development, `deploy/docker-compose.matter.yml` builds the adapter image from this checkout (its `repo` build context is the
repository root) and runs it against a backend's workload gateway:

```bash
export REEVE_GATEWAY_URL=ws://<backend>/ws/workloads/<instance id> REEVE_WORKLOAD_TOKEN=<token>
docker compose -f deploy/docker-compose.matter.yml up -d --build
```

It uses host networking because devices are found over mDNS. It sets `stop_grace_period: 45s` instead of Compose's 10 s default,
so the adapter can finish flushing its store on shutdown. Keep it. The variables are listed in
[configuration.md](./configuration.md#standalone-compose); the shutdown steps are in the
[adapter architecture](../architecture/adapter.md#process-lifecycle).

### Bluetooth proxy

See [bluetooth.md](./bluetooth.md#reeve-ble-proxy-the-radio-stays-where-it-is). In short: run it on the machine with the dongle,
with host networking (an HCI socket belongs to a network namespace, so a bridged container sees no radio), the two capabilities
`NET_RAW` and `NET_ADMIN`, a mandatory token, a TLS certificate and key (or the explicit `REEVE_BLE_PROXY_TRANSPORT=plain`), and
`restart: unless-stopped`, which it relies on to recover when the dongle re-enumerates.

## Maintenance actions and repair flows

| Name | Kind | Use when |
|---|---|---|
| Restart Matter Adapter | Repair flow | The `matter_reconnect_reemit_unsettled` issue offers it. The flow does not restart anything: it tells you to restart the adapter and records an audit entry. No re-commissioning is involved |
| Import the Thread network again | Repair flow | The imported Thread network went stale. See [thread.md](./thread.md) |
| Refresh vendor packs | Instance action | A vendor pack source changed and you do not want to wait for the next fetch. It reports what each source answered. Only the replica holding the vendor pack fetch lease fetches; on another replica the action says it fetched nothing, and running it again may reach the holder |

A device whose capabilities changed after a firmware update is re-read with Reeve's own *Rediscover* device action. A node whose
credentials are corrupt is removed with *Remove device*, factory-reset and paired again. The issues that start a repair flow are in
[issues-and-metrics.md](./issues-and-metrics.md).

## Operator-visible waits

| Operation | Up to |
|---|---|
| Pairing: discovery | 180 s, with the plugin waiting 210 s |
| Fabric reset | the commission wait plus 30 s, because a pairing past the secure session cannot be stopped |
| Firmware availability check | 150 s |
| Device identity read after pairing | three attempts with backoff, for sleepy Thread devices |
| First fabric check after an adapter start | Runs when the adapter announces itself, after its controller is ready, with no wait of its own. A read answered `not_ready` counts as neither a failure nor a success |

A new adapter process holds no subscriptions and no vendor schema. The plugin re-subscribes every stored node and pushes the
schema again, so sleepy devices stay stale after an adapter restart until their next check-in.

Removing a device is best effort on the device side. A dead node or a stopped adapter never blocks removal in Reeve; a device that
never received the removal still holds Reeve's fabric and needs a factory reset before it can be paired again.
