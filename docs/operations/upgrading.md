# Upgrading

The plugin, the `matter-adapter` image and the `reeve-ble-proxy` image share one version. What changed in each release is in the
[CHANGELOG](../../CHANGELOG.md).

## Host floor

Each release states the lowest Reeve SDK version it runs on as `minSdkVersion` in its manifest. The floor is the version of the
Reeve SDK packages the plugin is built against. A backend that provides an older SDK, or another major version, refuses the
release at preflight, and an automatic update does not apply. Upgrade the backend first.

The release is signed with ML-DSA-65, the only signature a Reeve host that supports SDK 1.4.0 verifies.

Automatic updates do not cross a major version. A major release is a manual update that you approve; the subscription then
follows the new major.

## .NET runtime

Each release carries one plugin build, for `net11.0`, so the backend must run on .NET 11. A backend on an older runtime refuses
the release (`target_framework_unsupported: requires .NET 11`) and keeps the plugin it has. The adapter image does not depend on
the backend's runtime.

## What happens during an update

- An update that changes the workload's privileges, such as `fsGroup`, asks you to approve them before the
  workload is swapped.
- During a rolling update the old and new adapter pods overlap briefly, and the store's generation counter makes sure only one of them can
  write: the loser exits with code 75. A periodic ownership check, every five minutes, lets an idle
  process that lost the store find out without writing.
- Backend replicas run the old and new plugin side by side for the length of a rolling upgrade. A
  replica that cannot read a frame from the other version marks a gap and recovers on the next checkpoint or re-interview. The
  checkpoint schema only gains optional members, so both directions keep working.
- A new adapter process re-subscribes every node and reloads vendor packs. Sleepy devices read as
  stale until their next check-in.

## Scroll wheels on rotary remotes

A remote with scroll wheels that was shown as separate buttons for each direction and each push is shown with one dial per wheel. After the update the plugin reads the remote again when it reconnects and, while the remote sleeps, when a button or wheel on it is
used. Until a read reaches every endpoint the remote keeps its separate buttons, so press or turn it once if the dials have not
appeared. If that does not bring them, wait a minute and use it again.

Set up again every automation that used one of the separate rotation buttons: choose the dial and its Rotate event. Until then those automations report that the channel is missing. Automations on the push keep working.

## From 1.x to 2.0.0

Release 2.0.0 is a major release, so it is not applied automatically. Before you approve it:

1. **Heap size.** The `nodeOptions` parameter no longer reaches Node.js. If you changed it, set the new `maxOldSpaceMb` parameter
   instead: the number of MiB from your `--max-old-space-size=N`, or `0` (the default) to keep old space at a third of the
   container memory limit, as before. Then clear `nodeOptions`. Until you do, a value of exactly `--max-old-space-size=N` (N from
   128 to 8192) is still used while `maxOldSpaceMb` is `0`, and anything else is ignored; the adapter logs a warning about it at
   every start. The 1.x default `--max-old-space-size-percentage=33` needs nothing and logs nothing. Heap-snapshot and debugger flags can no longer be set through the plugin, see
   [Heap snapshots](./configuration.md#heap-snapshots).
2. **BLE proxy TLS.** If you use `reeve-ble-proxy` over plain `ws://`, Bluetooth commissioning stops until you act, because
   both ends now default to TLS: the 2.0.0 proxy refuses to start without a certificate, and the adapter does not dial `ws://`.
   `bleProxyRequireTls` is gone; `bleProxyTransport` replaces it and is `tls` whatever the old setting was. Either:
   - move to TLS: give the proxy a certificate for the name or address in `bleProxyEndpoint` and its key
     (`REEVE_BLE_PROXY_TLS_CERT`, `REEVE_BLE_PROXY_TLS_KEY`), put a private CA in the host setting `Tls__TrustedCaCertificates`
     and restart the host, and change `bleProxyEndpoint` to `wss://`
     (see [TLS with the compose file](./bluetooth.md#tls-with-the-compose-file)); or
   - keep plain `ws://` on a network you trust: start the proxy with `REEVE_BLE_PROXY_TRANSPORT=plain` and set
     `bleProxyTransport` to `plain` (see [Plain ws://](./bluetooth.md#plain-ws)).

   A proxy already on `wss://` keeps working; update it to 2.0.0 with its certificate as before.

## Updating `reeve-ble-proxy`

The proxy is not part of the plugin install. Pull the new image and recreate the container with the same token; the adapter
redials with a backoff until it answers. A commissioning that was in flight fails and is started again. Keep the proxy and the
plugin on the same version.
