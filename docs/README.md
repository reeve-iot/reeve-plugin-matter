# Documentation

## Operators and users

- [Operations](./operations/README.md): requirements, install and repair flows.
  - [Configuration reference](./operations/configuration.md): every parameter and setting with its default and effect.
  - [Thread with your own border router](./operations/thread.md).
  - [Bluetooth commissioning](./operations/bluetooth.md) through an ESPHome board or `reeve-ble-proxy`.
  - [Issues and metrics](./operations/issues-and-metrics.md): the Repair issues the plugin raises and the metrics it exports.
  - [Upgrading](./operations/upgrading.md) and [backup and restore](./operations/backup-and-restore.md).
- [FAQ](./faq.md): known problems with their fixes, and common questions.
- [Cluster mapping reference](./reference/matter-cluster-mapping.md): which Matter cluster becomes which Reeve device, with every
  unit, scale and enum.
- [Vendor packs](./reference/vendor-packs.md): writing, serving and debugging the data that teaches the plugin a manufacturer's own
  clusters.

## Contributors

- [Contributing](../CONTRIBUTING.md): build, test, pull requests and releases.
- [Development](./development/README.md): pins, the generated model table, how the images are built.
- [Architecture](./architecture/README.md): purpose, building blocks, runtime model, rules and invariants, and topic pages for the
  adapter, the plugin, Bluetooth, Thread, cameras and flows.
- [CHANGELOG](../CHANGELOG.md).
