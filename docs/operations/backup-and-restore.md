# Backup and restore

## What holds what

| State | Lives in | Backed up by |
|---|---|---|
| The Matter fabric: root CA key, fabric table, node certificates, matter.js's per-node state | One object in the plugin's object storage | Reeve's own storage backup |
| Node records, interview results, vendor pack bundles | The plugin's object storage | Reeve's own storage backup |
| The Thread network (dataset, network key) | Your border router | You, like any other infrastructure. A pasted `threadDataset` is a workload parameter and travels with them |
| Downloaded firmware images | The adapter's `ota-images` volume | Nothing. It is a cache; losing it costs re-downloads |

Backing up the fabric is an infrastructure job: whatever already backs up the database behind Reeve's object storage covers it, see
[Reeve's backup guide](https://github.com/reeve-iot/reeve/blob/main/docs/operations/backup-and-restore.md). There is no in-app "back up the Matter fabric" action. Devices on Wi-Fi or Ethernet need nothing beyond the fabric.

The fabric backup contains the fabric's root CA private key. Protect it like any other credential store.

## Restore

Restore Reeve's storage as a whole, then start the backend. The adapter reloads its store from the plugin, and once it is connected the plugin restores the imported Thread network and reads Basic Information from the commissioned nodes. It raises the `matter_fabric_unverified` issue when none of them answers, and clears it when one does. Every commissioned device keeps working with no re-pairing, because a
restore brings back the same fabric, not a new one.

Two things a restore must never be:

- A fork: do not run a restored copy of the same storage beside the original. Two controllers with one fabric fight over the same
  devices, and the store's generation counter only protects one storage, not two copies of it.
- Empty: an adapter that finds no store starts a new one and logs `matter storage is empty — starting a fresh store`. The next
  pairing then creates a new fabric, and the devices already paired stay with the old one. Look for that log line, and compare the
  fabric id as described below, before pairing anything. If the plugin's node records were restored but the matter.js store was not,
  the plugin raises `matter_fabric_unverified`.

Rehearse a restore on a copy before relying on it: restore into an isolated instance and confirm that the compressed fabric id equals the original's. The adapter logs it as `globalFabricId` in its
`matter storage and controller ready` line and sends it as `fabricGlobalId` in the metadata of its health frame (16 hex characters, a public value). A different id means a new fabric, not a restore. Do not
let a rehearsal adapter reach the devices while the original runs.
