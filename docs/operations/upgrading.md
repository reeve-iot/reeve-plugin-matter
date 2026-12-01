# Upgrading

The plugin, the `matter-adapter` image and the `reeve-ble-proxy` image share one version. What changed in each release is in the
[CHANGELOG](../../CHANGELOG.md).

## Host floor

Each release states the oldest backend it runs on as `minBackendVersion` in its manifest. The floor equals the version of the
Reeve contract packages the plugin is built against. A backend older than the floor refuses the release at preflight, and an
automatic update does not apply. Upgrade the backend first. Release 1.0.0 needs Reeve 1.0.0, and release 1.1.0 needs Reeve 1.1.0.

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

## Updating `reeve-ble-proxy`

The proxy is not part of the plugin install. Pull the new image and recreate the container with the same token; the adapter
redials with a backoff until it answers. A commissioning that was in flight fails and is started again. Keep the proxy and the
plugin on the same version.
