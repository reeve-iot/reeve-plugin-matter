# FAQ

Known problems (symptom, cause, fix) and common questions. Configuration is in [operations](./operations/README.md); the reasons behind
the behaviour described here are in [architecture](./architecture/README.md).

## General

### Can Reeve act as a Matter bridge, or show up in another app's pairing list?

No. The plugin is a controller only: it commissions and controls devices on its own fabric, does not advertise itself to other fabrics, and
never advertises over Bluetooth (only the central half of the BLE stack is enabled). HomeKit and Google Smart Home are separate plugins;
Matter devices do not appear there automatically.

### Can one installation hold several fabrics, one per household?

No. There is one fabric per plugin instance.

### Can I import the fabric of another controller?

No. The adapter builds its fabric itself, and there is no way to load a fabric from an exported blob. Devices paired into another fabric are shared to Reeve from that controller, or factory-reset and
paired again.

### Why does a removed device have to be factory-reset before it can be paired again?

Removal asks the device to drop Reeve's fabric. A device that is unreachable, or an adapter that is down, cannot do that, and removal in
Reeve never waits for it. Such a device still holds Reeve's fabric until it is reset.

### The adapter restarts with "Matter storage can no longer be persisted" and "compresses to … bytes"

The compressed store does not fit in one frame to the host (1 MiB), so the adapter refuses the save and stops with exit 75 instead of
having the session closed on every attempt. The change that tripped the limit is lost. When it was a commissioning, the device holds Reeve's fabric but the store does not know it; factory-reset that
device before pairing it again. Every commissioned peer adds to the store. Remove peers that are no longer in use; the store shrinks
with the next save.

## Commissioning

### A commissioning code is rejected

The code is either an 11-digit manual code or a QR payload starting with `MT:`, and it is valid only while the device is in pairing mode. If
commissioning fails, factory-reset the device and put it back into pairing mode before retrying.

### A commissioning takes three minutes to fail

The plugin gives the adapter 180 s to commission a device, because switching a device from Bluetooth to Wi-Fi or joining a Thread mesh can
take over two minutes. A doomed attempt therefore fails after three minutes, not one. The plugin waits 210 s for the adapter's answer.

### "Share device" says the device is busy

Cause: a device answers `BUSY` when a commissioning window is already open, by any administrator, and also when a fail-safe is armed. The
flow reads who holds the window. It closes its own abandoned window after a short wait. A window another administrator or the device's
physical button opened is closed only after you confirm, because revoking it cancels someone else's pairing. If no window is open, a pairing
in progress elsewhere has armed a fail-safe.

Fix: confirm the revoke if the other window is not needed, or retry once the other pairing has finished.
See [share-device-window.md](./architecture/share-device-window.md).

## Thread

### Commissioned, but the device is unreachable

Cause: the adapter's host cannot route to the mesh.

Fix, on the host that runs the adapter:

- `ip -6 route show` lists a route to the border router's off-mesh prefix, learned from its Router Advertisement. If it is missing, the
  [RA settings](./operations/thread.md#the-host-accepts-the-border-routers-routes) are not in effect on the interface that faces the LAN,
  or the advertisement does not arrive: check the switch for multicast filtering and the host firewall for ICMPv6.
- A Docker or Kubernetes host must use `accept_ra = 2`; `1` silently ignores the advertisement.
- The border router itself must be attached to the mesh. The status view says so (`border router is detached`).

### No `_matter._tcp` services from the mesh on the LAN

Cause: Thread devices are found through the mDNS records their border router publishes on the LAN, and those do not reach the adapter.
Browse for them from the adapter's host with `avahi-browse -rt _matter._tcp`. If the mesh's devices do not appear:

- the border router's backbone interface is not the LAN interface;
- `mdnsInterface`, or the interface `mdnsSubnet` resolved to (the `adapter started` log line names it), is not one the border router is on;
- mDNS (UDP 5353, `224.0.0.251` and `ff02::fb`) is blocked or not forwarded between the LAN and the VLAN the adapter is on.

Fix the one that applies. See [mDNS interface](./operations/thread.md#mdns-interface).

### `thread_dataset_unavailable`

Cause: the adapter had no dataset to give a Thread device during commissioning.

Fix: import the hub's network with the action "Use a hub's Thread network (sharing code from the hub)", or choose a `threadSource` and fill
in `threadBorderRouterUrl` or `threadDataset`, or share the device from its hub. When a source is configured, the message carries its reason:
see [the status view](./operations/thread.md#the-status-view).

### A Thread or Wi-Fi device shows unavailable although the hub is up

Cause: a device that lost its network and a sleepy device both fail every read the same way. The status view shows what the adapter knows
about the node's address and its subscription. If the adapter reports no operational address for several minutes and nothing the node sent
contradicts it, the device has lost its network (for Thread, the mesh it was a child of) rather than gone to sleep. A sleepy long-idle
device is reachable only at its Check-In, so after an adapter restart it stays stale until it next checks in. Polling an unreachable node
backs off up to 15 minutes.

Fix: for a lost network, bring the device back onto the mesh or Wi-Fi; for a sleepy device, wait for its
next check-in or wake it.

### A pasted dataset or a new border router URL has no effect

Cause: both reach the adapter as environment variables, which it reads at start.

Fix: save the parameter, then redeploy the adapter workload. On the Manual workload provider, render and deploy again.

## Bluetooth

### `ble_radio_not_powered`

Cause: the device can only be reached over Bluetooth (its QR code says so) and the `reeve-ble-proxy` host's radio is unusable. The
Bluetooth adapter may be down or blocked by `rfkill`, the proxy process may be unable to open the HCI socket (it needs `CAP_NET_RAW` and `CAP_NET_ADMIN`; the image
holds them as file capabilities, which `no-new-privileges` disables), or the proxy never answered. The message names the state, and the proxy's own log says why.

Fix: repair the proxy host and commission again. A device already on the network, and a manual or sharing code, are not affected. An
ESPHome board never raises this code.

### Bluetooth looks configured and finds nothing

Every layer above the radio reports this as "No device advertising this setup code was found", so check the radio first. The causes, in the order the log tells them apart:

1. The ESPHome board runs `bluetooth_proxy` passively. Set `active: true`.
2. The board was subscribed without the raw-advertisement bit and sends parsed advertisements Matter cannot read. The adapter warns
   `the board is sending parsed BLE advertisements`. Another client holding the board's single API subscription has the same effect.
3. The proxy or board is unreachable. The adapter repeats `the BLE proxy is still unreachable` about once a minute with `downForMs`.
4. The radio reports `poweredOff` or `unauthorized`. The proxy names it at start-up, and the adapter refuses a Bluetooth-only commission
   at once with the remedy.
5. matter.js logs advertisements below `info`, so an absent advertisement line may only reflect the log level.

When the scan stops, the adapter logs its counters: a silent board, a board scanning with no Matter advertisement, or Matter advertisements
that arrived, in which case anything lost is on the adapter's side. For a dongle, on the machine that holds it, `hciconfig -a` lists the
adapter, `bluetooth.service` runs, and the `radio` field of the adapter's `BLE proxy connected` log line is `poweredOn`. A stale pinned `REEVE_BLE_PROXY_HCI`
is one cause on a proxy host.

### The proxy reports the radio as `poweredOff`

Cause: the proxy runs in a bridged container. An HCI socket belongs to a network namespace, so the container sees no adapter and noble
reports `poweredOff`. Publishing port 8460 fixes the port and leaves the radio invisible.

Fix: run it with `network_mode: host` and the capabilities `NET_RAW` and `NET_ADMIN`.

### The proxy reports `poweredOff` forever after the dongle was replugged

Cause: `REEVE_BLE_PROXY_HCI` pins an adapter index. A USB dongle keeps its index only until it re-enumerates (hci0 and hci1 swap under
load), and noble reads the index once.

Fix: unset `REEVE_BLE_PROXY_HCI`. The proxy then resolves the adapter from `/sys/class/bluetooth` at start-up, and when its adapter
disappears while another is present it exits with code 75 so the container restart policy brings it back on the right one. Keep
`restart: unless-stopped`.

### A dongle answers no HCI command at all

Symptom: `command tx timeout`, `Read reg16 failed (-110)`, repeated USB resets.

Cause: the proxy drives the raw HCI socket itself, but the controller must have been initialised, and `bluetoothd` does that. With
`bluetooth.service` masked the dongle reads as broken hardware when it is fine.

Fix: unmask and start `bluetooth.service`. Sharing the adapter with `bluetoothd` is fine; do not `hciconfig hciN down` and do not stop
`bluetoothd`.

### After an interrupted commissioning every attempt goes silent

Symptom: the first attempt logs `BleChannel … disconnected while trying to connect` or is killed mid-connect. Every later attempt discovers
the device quickly, logs `Establish PASE to device`, and then logs no `BleChannel` line at all until it times out.

Cause: a Bluetooth controller may have only one outstanding LE connection request. An aborted attempt leaves one pending in noble and in the
dongle's firmware, and every later connect queues behind it. Scanning keeps working because it is a different code path. Nothing detects
this automatically.

Fix: reset both halves.

```bash
sudo hciconfig hci0 reset
```

Run it on the machine with the dongle, then restart the proxy for a fresh noble and HCI socket.

### Repair shows "BLE proxy refused: TLS is required and the address is plain ws://"

Symptom: Bluetooth commissioning finds no radio; everything else works. The adapter log has `refusing the BLE proxy` at `error`.

Cause: `bleProxyTransport` is `tls`, the default since release 2.0.0, and `bleProxyEndpoint` is `ws://`, so the adapter does not
dial it. That holds for a loopback address too.

Fix: give the proxy `REEVE_BLE_PROXY_TLS_CERT` and `REEVE_BLE_PROXY_TLS_KEY` and use `wss://`, or set `bleProxyTransport` to
`plain` (and `REEVE_BLE_PROXY_TRANSPORT=plain` on the proxy) to use plain `ws://` on a network you trust, then redeploy the
adapter. The issue clears when the link connects. See [Plain ws://](./operations/bluetooth.md#plain-ws).

### reeve-ble-proxy refuses to start: "the BLE proxy serves TLS by default"

Cause: since release 2.0.0 the proxy serves TLS unless told otherwise, and it was started without `REEVE_BLE_PROXY_TLS_CERT` and
`REEVE_BLE_PROXY_TLS_KEY`.

Fix: give it a certificate and key, see [TLS with the compose file](./operations/bluetooth.md#tls-with-the-compose-file), or start
it with `REEVE_BLE_PROXY_TRANSPORT=plain` and set `bleProxyTransport` to `plain` in the plugin.

### The proxy answers HTTP 409

Cause: the proxy serves one client at a time and a previous client still holds the slot. The adapter closes its previous connection before
a retry, a failed handshake closes its socket, and a client that disappears is released when a ping is still unanswered at the next 10 s tick, within 10 to 20 s.

Fix: wait 20 s. Restart the proxy only if the holder is something other than this adapter.

### A connect retry fails with "already connected"

Cause: the radio still holds a half-open GATT link from the previous attempt. The adapter disconnects and waits before it retries, so this
clears on its own; if it repeats, restart the proxy.

### Commissioning over Bluetooth works but takes minutes

Cause: the ATT MTU exchange did not answer, so every BTP segment falls back to the 20-byte minimum and commissioning runs about twelve times
slower. The adapter logs a warning when the MTU never arrives.

Fix: move the radio closer to the device, or use a different dongle or board.

## Repair issues

### `matter_fabric_unverified`

Cause: the adapter is running, but none of the commissioned nodes answered a Basic Information read. The devices are off or
unreachable, the border router of Thread devices is offline, or the fabric is missing from the adapter.

Fix: power the devices and check the border router and the Thread source. The check runs when an adapter process announces itself, so
restart the adapter to run it again. The issue clears when a check finds a node that answers.

### `matter_reconnect_reemit_unsettled`

Cause: after the adapter session came back, some stored devices could not be described again, so their live state may be stale.

Fix: check that the devices are powered and, for Thread, that the border router is up. The plugin keeps retrying for about 15 minutes after the session is bound. If the problem
persists, restart the adapter; the plugin verifies the fabric again once the new adapter process announces itself.

### `matter_node_exposes_no_device`

Cause: the node joined the fabric but exposes no endpoint Reeve can use. A bridge with nothing paired behind it is an example.

Fix: pair child devices through the bridge manufacturer's app, or remove the node. The issue codes are listed in
[issues-and-metrics.md](./operations/issues-and-metrics.md).

### `matter_node_unlisted_in_reeve`

Cause: the Matter adapter holds a node that Reeve's device list does not, seen in two consecutive state-poll sweeps. It is left over from a removal that never reached the
adapter, or from a duplicate that was evicted by an older version. The plugin ignores the node's reachability reports, so it
creates no device and no "No operational address" warning, and lists the node under "Held by the adapter, not listed in
Reeve" on the Matter status page. It never removes the node by itself.

Fix: run Remove device, leave the device selection empty and enter the node id from the issue under "Node ID not listed". The
adapter then decommissions the node and the issue clears.

### Remove device says the adapter did not remove the node

Cause: the adapter is not running, did not answer within the bound or refused. The device stays listed in Reeve, so the adapter
never keeps a node Reeve has forgotten, but the adapter may still drop the node after the plugin stopped waiting.

Fix: start the adapter and run Remove device again; it succeeds once the adapter confirms the removal.

## Firmware updates

### A firmware check shows no update

Absence of an offer does not mean the device is up to date. It covers these cases:

- the device runs the newest published image
- its vendor has published nothing to the CSA ledger
- nobody has asked the ledger yet
- the adapter cannot read the version the device runs
- the image the adapter holds is no longer newer than what the device runs

A check reports an unreachable ledger (`dcl_unreachable`) and a full image volume (`storage_full`) as failures of their own. The
message "cannot take an update right now" (error code `not_applicable`) means the node carries no OTA Requestor or has no live
subscription to hear the announcement on; try again when the device is awake. For a vendor that publishes nothing, the answer stays
"No update is known for node ...".

### An update vanished without a result

The update queue and the record of how the last update ended live in adapter memory. A node absent from both after an update was started
means the adapter restarted during the transfer; the update did not complete. Start it again.

## Vendor packs

### A vendor pack edit does nothing

Cause: only `pack.json` is fetched conditionally, by its ETag. Changing a ZAP file without changing `pack.json` (its version, say) publishes
nothing. Sources are fetched daily.

Fix: bump the version in `pack.json`, then run "Refresh vendor packs" to fetch at once. A source that is not an `http(s)` URL fails the same
way every time until it is edited. Clusters with a vendor prefix above matter.js's limit, standard cluster ids, and unknown base types are
refused per cluster and reported as an issue against the source. See [the vendor pack reference](./reference/vendor-packs.md).

## Cameras

### A camera viewer cannot connect after the backend replica moved

Cause: the media plane's source names one replica's pod address. After a reschedule the path dials an address nobody answers, and only a
viewer whose request lands on the current owner rewrites it.

Fix: open the stream again; a request that reaches the replica holding the adapter session repairs the path.
See [camera-media-plane.md](./architecture/camera-media-plane.md).
