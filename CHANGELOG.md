# Changelog

All notable changes to this project are documented in this file. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project uses [Semantic Versioning](https://semver.org/).
The plugin, the `matter-adapter` image and the `reeve-ble-proxy` image are released together under one version.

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

[1.0.0]: https://github.com/reeve-iot/reeve-plugin-matter/releases/tag/v1.0.0
