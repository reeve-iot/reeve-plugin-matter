# Bluetooth radio

Bluetooth LE is used only to commission a device that is still in its box. The adapter reaches a radio over the network through one narrow seam, `ProxyRadio`, with these implementations: `EsphomeProxyRadio` (an ESP32 running ESPHome, native API on TCP 6053), `LinkProxyRadio` (a WebSocket client to `reeve-ble-proxy`, which drives a USB dongle through `NobleProxyRadio`) and `NobleProxyRadio` itself. `ReconnectingProxyRadio` wraps a networked one, and `ReeveBleProxy` is the matter.js `Ble` built over whichever radio is installed. The radio is remote because the controller runs in a container on a host that may have no Bluetooth hardware. The operator guide is [Bluetooth setup](../operations/bluetooth.md).

## Scanning and connecting

- A controller cannot scan and open an LE connection at the same time. The radio pauses the scan before a connect and resumes it only when it holds no connection and no connect is in flight. Pause and resume are separate from stop and start, because stop and start carry the caller's intent.
- A sighting from before the current scan, compared by a per-scan generation counter, does not prove the device is still there, so a connect hears it again first. The radio bounds a connect with its own deadline.
- The radio waits up to 2 s for noble's `mtu` event after a connect instead of reading the MTU. If it never answers, every BTP segment falls back to the 20-byte floor and commissioning is much slower. The result is logged (info if answered, warn if not), because nothing else separates it from a slow device.
- `withResponse` is the inverse of noble's `withoutResponse` argument. Inverted, BTP works until under load and then drops a segment. Only a write-with-response is awaited on the ESPHome path.
- Matter's BTP indicate characteristic may support `indicate` rather than `notify`, so the radio asks the characteristic and logs its properties. Notification listeners are removed on disconnect, because noble reuses `Characteristic` objects across reconnects. Each listener failure is isolated, because dropped GATT notifications strand a BTP session mid-handshake.
- Scanning never fails from the scanner's point of view. A refused scan is logged once and Bluetooth finds nothing in that discovery, so a radio that cannot scan does not break a commissioning that would succeed over IP. A scan requested before the radio is up is deferred, not refused. Non-connectable advertisements are skipped. Each advertisement is reported to the adapter, and the log notes a peripheral once. The controller stops the scan explicitly after a commissioning ends.

## The BLE channel

- The channel is registered before the handshake, and the handshake request is written before subscribing.
- A failed open is attempted up to three times in all (waiting 3 s, then 6 s between attempts), but only after disconnecting the half-open link and waiting.
- BTP stops on a disconnect and retries on anything else. A peripheral the radio no longer holds, or a radio that died, surfaces as a distinct `disconnected` error, and the proxy reports `reason: disconnected` so the client acts on it and not on message wording.
- UUIDs are normalised to one spelling, because matter.js uses uppercase with dashes and noble lowercase without.

## ESPHome transport

- The board's advertisement subscription owns the client's GATT slots, so unsubscribing while a connection is open kills the link. The unsubscribe is held back and released when the radio is idle.
- The firmware never writes the CCCD, so the adapter writes it after `register_for_notify` (indicate when the characteristic offers it, notify otherwise). A GATT service list is not cached, because a Matter device's GATT database differs between commissioning and operation. A full descriptor list is required, because the firmware only sets up notifications when descriptors are present.
- The adapter claims API version 1.10, the oldest that has every shape needed. Before 1.14 the firmware has an extra authentication step (message id 3) that newer firmware never answers, so the adapter sends it only to older firmware. Keep-alive pings go both ways, and a dead link is an unanswered ping.
- Scan counters (advertisements and Matter advertisements) are logged when the scan stops, with a three-way reading: the board is silent, the board scans but sees no Matter service, or Matter advertisements arrived and anything lost is on the adapter's side.

## Link liveness and the proxy server

- A proxy reached over a network can die without any single operation failing: sleep, a Wi-Fi roam or NAT expiry produce no FIN or RST. Both ends ping every 10 s, and a ping still unanswered at the next tick means the link is dead (10 to 20 s). The socket is then terminated, and every outstanding request fails at once instead of each waiting a full deadline.
- The proxy serves one client. A failed `hello` closes the socket, because the proxy serves one client and a lingering socket would make every later dial, including another replica's, answer HTTP 409. A frame the client does not understand is dropped without dropping the link. Correlation ids must be non-negative integers, and base64 is validated before decoding, because `Buffer.from` skips unknown characters and silently shortens a corrupted payload.
- A session that ends releases every peripheral it connected. A GATT connection that outlives its session is how a device pairs once and never again. `hello` comes first, because the following operations carry a security handshake.
- Reconnecting radio: a missing radio is not an error state. The adapter installs the networked radio whether or not the board or proxy answers at boot, and dials forever with exponential backoff capped at 30 s. While the radio is absent it reports `unknown` (not `poweredOn`), and repeats "the BLE proxy is still unreachable" on a wall-clock cadence. A scan wanted before a drop is re-issued by the wrapper.

## Radio fault classification

`radioFault.ts` is shared by the proxy host (start-up watch, refused scans) and the adapter (refused commissioning), so a fault reads the same on both sides but names the cause for the transport in use.

- An ESPHome board reports its scanner, not an adapter. It says nothing until a scan is subscribed and `stopped` whenever none is, so only `unsupported` is a fault for it.
- A Bluetooth-only commissioning (the QR says BLE and not IP) is refused immediately, with the remedy, when the installed radio has a definitive fault, instead of waiting out discovery. This never applies to an ESPHome board, an unreachable proxy or a starting one. A dongle may report `poweredOff` for up to 8 s while reloading firmware, and a connected proxy may report `unknown` for up to 15 s before that counts as never answering.
- Permission failures (`EPERM`, `EACCES` opening the HCI socket) are named exactly, and otherwise nothing is said rather than guessed. `unauthorized` and `unsupported` are verdicts and are not waited out.
- When commissioning fails and the BLE channel never stirred, the adapter lists three possibilities and asserts none, because matter.js logs advertisement traffic below info. It suggests the `hciconfig` reset only for a dongle on a host that can run it, never for an ESP32.
- The longest connect timeout a proxy may be configured with is bounded by a cap derived from the adapter's own 120 s request deadline (57.5 s, see the [deadlines table](./README.md#deadlines-that-must-stay-ordered)).

## HCI adapter binding

`@stoprocent/noble` reads `NOBLE_HCI_DEVICE_ID` once, at require time. A USB dongle keeps its index only until it re-enumerates (`hci0` and `hci1` swap under load), so a pinned index can report `poweredOff` forever. When no index is configured, the proxy resolves the adapter from `/sys/class/bluetooth` before noble is loaded.

If the radio later stops being `poweredOn` and the adapter it bound is gone while another is present, the process exits with code 75 immediately and without a graceful close, because its socket is on an adapter that no longer exists. The container restart policy then re-resolves. If its adapter is still there, a restart would not help, so it keeps running. With no adapter at all it also keeps running, because a restart policy would only spin the container. `bindingVerdict` in `ble/hciBinding.ts` makes this decision. A proxy run by hand has no supervisor, so it exits and stays exited.
