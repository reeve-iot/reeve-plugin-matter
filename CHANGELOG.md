# Changelog

All notable changes to this project are documented in this file. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project uses [Semantic Versioning](https://semver.org/).
The plugin, the `matter-adapter` image and the `reeve-ble-proxy` image are released together under one version.

## [1.1.0] - 2026-12-01

Security fixes from an audit of the plugin, the adapter and the proxy, built against the Reeve 1.1.0 SDK. It needs Reeve 1.1.0
or later.

### Changed

- Built against the Reeve 1.1.0 SDK: `Reeve.PluginAbstractions`, `Reeve.Adapters.Protocol` and `@reeve-iot/workload-client`
  1.1.0. `minBackendVersion` rises to 1.1.0, so a Reeve 1.0.x backend refuses this release; upgrade the backend first.
- The release is packed and signed with `Reeve.PluginDev` 1.1.0, whose signature covers every file of the build (the
  `reeve-build-v1` digest that Reeve 1.1.0 verifies), not only the entry assembly.

### Security

- The adapter no longer writes the fields of Matter commands to its log. At the `info` log level matter.js logged every
  Invoke and Write with its fields, as names or as raw TLV bytes, so a Wi-Fi passphrase sent at commissioning, a door-lock
  PIN or a group key could reach the container log; the marker words the log redactor looks for cannot catch hex bytes.
  Those lines, and the debug line that prints a value written to the controller's own node, now name the interaction and
  withhold its paths and fields, at every level. The command path and status of a failed command are withheld with them.
- A vendor pack whose `https://` source is redirected to plain `http://` is refused instead of being compiled with a
  warning, since plain http can be altered in transit and a pack decides which commands a canonical control sends. The
  last good pack stays in use.
- `reeve-ble-proxy` answers a plain HTTP request with 426 and closes it, drops a client that has not finished its TLS
  handshake or sent its headers within 10 s, and caps a WebSocket message at 1 MiB on both ends (the `ws` default is
  100 MiB), so a client on the LAN cannot park sockets without a token.
- The proxy's and the adapter's own maps of Bluetooth advertisers keep at most 1024 Matter advertisers, forgetting the
  ones heard longest ago, so a nearby device rotating random addresses no longer grows them or the log without bound. The
  BLE library underneath keeps its own list of advertisers, which this does not bound.
- The adapter caps the fabric store it loads and saves at 64 MiB inflated, and an unreadable store is reported without
  the parser's quote of the text around the fault, which could hold a few characters of key material.
- `deploy/docker-compose.ble-proxy.yml` drops every capability but `NET_RAW`, `NET_ADMIN` and `DAC_OVERRIDE` and sets
  `no-new-privileges`.
- The commission request, the opened commissioning window and the commission flow's inputs print their setup code, pairing
  codes and Wi-Fi passphrase as redacted in `ToString()`.
- Renovate pins GitHub Actions to commit digests and container images to image digests.

### Fixed

- A thread-status frame with a null border router or null addresses, or a reachability frame with a null node, no longer
  throws out of the plugin's frame handler.
- Development dependencies: vite 8.4.0 and source-map-js 1.3.0 (GHSA-9jrq-w75r-8gcw, GHSA-rq7h-c2jc-7f22,
  GHSA-vfpm-58rq-9qcg, GHSA-r825-w8mm-5pxw, GHSA-587h-7wmj-h5pm, GHSA-698v-4r3x-3vcv, GHSA-68fv-2mgg-jv7q). They are only
  used by the tests and are not in any image.

## [1.0.0] - 2026-11-28

First release, built against the Reeve 1.0.0 SDK. It needs Reeve 1.0.0 or later.

### Added

- The Matter plugin, published as a signed OCI artifact at `ghcr.io/reeve-iot/reeve-plugin-matter`, and the `matter-adapter`
  image `ghcr.io/reeve-iot/reeve-plugin-matter/matter-adapter`, deployed by Reeve as the plugin's workload.
- A matter.js controller that commissions devices over Wi-Fi, Ethernet and Thread from a QR or manual code, keeps them
  subscribed and maps their clusters to Reeve's typed devices. The fabric is stored in Reeve's object storage, so rescheduling
  the adapter never loses it.
- Thread through your own border router: a pasted dataset, the ot-br-posix REST API, the REST API behind an authenticating
  reverse proxy, or read-only `ot-ctl` over SSH with a pinned host key. A hub's Thread network can be imported with its sharing
  code or from the Reeve app's phone.
- Bluetooth commissioning of factory-fresh devices through an ESP32 running ESPHome or through the `reeve-ble-proxy` image
  `ghcr.io/reeve-iot/reeve-plugin-matter/reeve-ble-proxy`, which lends a machine's Bluetooth dongle to the adapter.
- mDNS discovery on all interfaces, one interface or one subnet.
- Actions to pair, identify and remove a device, share it with another controller, manage its administrators, update its
  firmware (checked against the CSA distributed compliance ledger), reset the fabric storage and refresh the vendor packs.
- Two repair flows: importing a hub's Thread network again, and a guided adapter restart that records the request.
- Camera support: the plugin allocates a video stream on a Matter camera and negotiates WebRTC sessions with it. Vendor packs teach the plugin a manufacturer's own clusters.
- Third-party notices for the plugin, the adapter image and the proxy image.

[1.1.0]: https://github.com/reeve-iot/reeve-plugin-matter/releases/tag/v1.1.0
[1.0.0]: https://github.com/reeve-iot/reeve-plugin-matter/releases/tag/v1.0.0
