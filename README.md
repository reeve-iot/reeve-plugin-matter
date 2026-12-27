# Reeve Matter

A [Reeve](https://github.com/reeve-iot/reeve) plugin that adds Matter devices to Reeve. It commissions devices over Wi-Fi,
Ethernet and Thread, keeps them subscribed, maps their clusters to Reeve's typed devices and sends commands back.

Documentation and the product overview: [reeve-iot.dev](https://reeve-iot.dev).

It is a Matter controller and nothing else. It has no Thread radio and runs no border router: Thread devices are reached
through your own border router over IPv6. It has no Bluetooth radio either: factory-fresh devices are commissioned through an
ESP32 running ESPHome or through `reeve-ble-proxy` on a machine that holds a Bluetooth dongle. A device that is already on a
network, for example one paired by a phone or another hub first, is shared to Reeve and needs neither.

## Parts

The repository has four parts and ships three artefacts, the plugin and two container images, under one version:

| Part | What it is |
|---|---|
| `src/Reeve.Plugins.Matter` | The plugin. Reeve loads it in-process on every backend replica. It owns flows, device actions, cluster mapping and the stored fabric. Published as an OCI artifact. |
| `src/Reeve.Matter.Protocol` | The Matter wire messages and frame kinds the plugin and the adapter exchange. Compiled into the plugin. |
| `src/Reeve.Adapters.Matter.Node` | The adapter: a [matter.js](https://github.com/matter-js/matter.js) controller in a container image that Reeve deploys as a workload. |
| The same Node tree, `Dockerfile.ble-proxy` | `reeve-ble-proxy`, a second image that lends the Bluetooth dongle of a machine to the adapter over the network. You run it yourself; the plugin does not deploy it. |

```text
 Reeve backend                          Adapter (matter.js controller)
 ┌──────────────────────────┐           ┌──────────────────────────────┐
 │ plugin host              │           │ Matter controller, mDNS      │
 │  └ Reeve.Plugins.Matter  │           │ host network, IPv6           │──► your Thread border
 │ workload provider ───────┼─ deploys ─►                              │    router, over IPv6
 │ workload gateway ◄───────┼─ session (opened by the adapter) ────────┤
 └──────────────────────────┘           └──────────────────────────────┘
```

The adapter keeps no Matter identity of its own. matter.js's whole store, root CA key included, travels over the workload
session and the plugin keeps it in Reeve's object storage, so rescheduling or rebuilding the adapter never loses the fabric.

## Requirements

- A Reeve host that provides SDK 1.17.0 or a later 1.x (release 2.8.0 runs on a host with SDK 1.14.1, release 2.7.0 runs on a host with SDK 1.13.0, release 2.6.0 runs on a host with SDK 1.12.0, release 2.5.0 runs on a host with SDK 1.10.0, releases 2.3.0 to 2.4.0 on a host with SDK 1.9.0, release 2.2.0 runs on a host with SDK 1.6.0, release 2.1.4 and older on a host with SDK 1.4.0, and
  release 2.0.1 and older on older hosts).
- A workload provider (for example Docker or Kubernetes) that can run a `linux/amd64` or `linux/arm64` container on the host network with multicast and
  IPv6. The adapter needs no capability, device or root: it runs as user 1000 and asks only for `fsGroup: 1000` on its volume.
- For Thread devices, a Thread border router of your own.
- For factory-fresh devices that commission over Bluetooth, an ESP32 running ESPHome 2026.6 or newer, or `reeve-ble-proxy` on a
  Linux machine with a Bluetooth dongle.

## Installation

Install **Matter** from the plugin marketplace in Reeve, or add the OCI reference `ghcr.io/reeve-iot/reeve-plugin-matter`
yourself. The plugin manifest pins the adapter image `ghcr.io/reeve-iot/reeve-plugin-matter/matter-adapter` by digest, so you
never deploy it by hand. Grant the required permissions (`storage`, `workloads.deploy` and `workloads.command`) and approve the workload's `fsGroup` privilege. The `cache` and `http.outbound` permissions are optional.

In the install wizard choose a Thread source, a Bluetooth radio and an mDNS scope, or keep the defaults for a Wi-Fi and Ethernet
controller that discovers on every interface. Then pair a device with its QR or manual code. See
[operations](docs/operations/README.md) for the details.

The `reeve-ble-proxy` image is `ghcr.io/reeve-iot/reeve-plugin-matter/reeve-ble-proxy`; see
[Bluetooth commissioning](docs/operations/bluetooth.md#reeve-ble-proxy-the-radio-stays-where-it-is).
`deploy/docker-compose.ble-proxy.yml` runs that image at the tag set in the file, which is the release the file belongs to
(`2.8.0` in the 2.8.0 tree). Take the file from the tag of the release you run.

## Documentation

- [Operations](docs/operations/README.md): install, [configuration](docs/operations/configuration.md),
  [Thread](docs/operations/thread.md), [Bluetooth](docs/operations/bluetooth.md), [upgrading](docs/operations/upgrading.md) and
  [backup and restore](docs/operations/backup-and-restore.md).
- [FAQ](docs/faq.md): known problems and common questions.
- [Architecture](docs/architecture/README.md): how the plugin and the adapter work.
- [Cluster mapping](docs/reference/matter-cluster-mapping.md) and [vendor packs](docs/reference/vendor-packs.md): reference.
- [Contributing](CONTRIBUTING.md): building, testing and releasing.

## Licence

MIT, see [LICENSE](LICENSE). The released artefacts carry the notices of the third-party works they ship, see
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
