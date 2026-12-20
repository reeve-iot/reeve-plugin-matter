# The plugin

`src/Reeve.Plugins.Matter` is the in-process plugin the backend loads. It implements `IInputPlugin`, `IOutputPlugin` and `IPluginDiagnostics`, owns the config and repair flows and the device actions, persists the fabric through `IObjectStorage`, maps Matter clusters to typed devices and translates Reeve commands into Matter invokes and writes. It never talks to a device itself: every device operation is a command to the adapter ([adapter.md](./adapter.md)).

## Permissions

| Permission | Required | Use |
|---|---|---|
| `storage` | yes | The matter.js store (`matterjs/{instanceId}/store`), node records (`matter/{instanceId}/...`), vendor pack bundles. Without it the plugin fails closed with an actionable health message, and the adapter gets `storage_unavailable`. The adapter retries a failed load every 10 s, and a save or check that gets it stops the adapter with exit 75 |
| `workloads.deploy`, `workloads.command` | yes | Deploy the adapter workload and send it commands |
| `cache` | no | Session health, the commission-command marker and the sharing-code marker. Without it they fall back to object storage, and replicas cannot render the owner's observations as fresh |
| `http.outbound` | no | Fetching vendor packs. Without it no pack is fetched |

## Replicas

The plugin object lives on every replica. The adapter workload and its session live on one, the holder.

Only the holder interviews nodes, subscribes, sends commands and runs the state sweep. A non-holder asks the host for the owner and routes operations to it with a short budget: an answer that says "cannot place" is usable, an unbounded wait is not. Ownership is re-asked per node during a sweep because it migrates. Ownership changes are logged once per change at Information. A handover to an already-known process runs no pass, because the old holder verified it.

### State replication

The host delivers the frames the holder received to every replica's observer, and each replica folds them into its own `MatterDeviceStateAccumulator`, the same state the holder builds. The frames a replica observes are `matterClusterSubscribeEvent`, `matterClusterEvent`, `matterSubscriptionEstablished`, `matterSubscriptionKeepAlive`, `matterNodeReachability`, `matterThreadStatus`, `matterIcdCheckin` and `matterAdapterStarted`. It never observes `matterKvRequest`, which carries the fabric's root CA key, or `matterCameraSignal`, which carries the ICE credentials of one negotiation. Freshness and liveness stamps use the owner's receive time carried in the frame, not the replica's clock. The apply path reads storage but never writes it.

### Gaps

A frame a replica cannot read is a gap, and the host only learns of a hole when the observer throws. A gap marks the replica's view incomplete: its checkpoint says `Complete = false` and every command it handles reads the device before translating. Two things clear the flag: restoring a checkpoint, or a full re-interview in which every stored node is walked and settles. A replica whose adapter session is held by another replica gets the first; every other replica that has an adapter session or cannot be placed runs the second; a replica with no session at all does not. An ordinary read does not clear it. While a gap stands, the replica's own checkpoint vouches for nothing. An incomplete view costs latency, not correctness. A node that was carried away and never decommissioned can keep a re-interview from settling, and the fix is to decommission it or restart the replica.

### Checkpoints

A checkpoint carries the accumulator plus the maps that discovery reads built (battery and vendor report targets, the endpoint a battery source sits on, friendly names, device type ids, the switch feature map, button ordinals), granted intervals, switch event numbers, folded-aggregate marks, the last adapter process id and the last border-router status. Whole clusters travel only for mapped clusters and for manufacturer clusters. Of every other standard cluster only the attributes the Endpoints view may show are carried. It never carries the KV store, fabric key material, ACLs, group keys, raw bytes, freshness stamps or reachability reports. Output is sorted so equal state is equal bytes, and an optional member is the only schema change that is safe in a rolling upgrade.

### Commands on a replica

The translation runs against a recording probe snapshot, so the set of clusters it consults is derived from the translator and cannot fall behind it. A replica that has applied everything the owner assigned translates from its own accumulator and reads nothing. Otherwise it reads the clusters the translation consulted and cannot vouch for, in at most three rounds, and treats the result as an overlay that is never seeded into the accumulator. A command that consults nothing (most of them) skips the ownership call. The ownership call carries a 2 s budget, the catch-up wait is 2 s, and the "current" answer is cached for 1 s.

### Replication switch

Host-side replication is controlled by the backend (`Workloads:ObservationReplication:Enabled`, see [running multiple replicas](https://github.com/reeve-iot/reeve/blob/main/docs/operations/running-multiple-replicas.md)) and follows `Coordination:Clustered` unless set explicitly. With it off, or on a single replica, every non-owner reads the device. A rolling plugin update suspends replication while two plugin versions are live. The status page's Replication section says which state a replica is in. The host metric `reeve_workload_observation_behind_owner_seconds` shows a replica falling behind, and `reeve_workload_observation_gaps_total{reason}` says why (for example `trimmed-past`, `owner-incomplete` or `cold-start`; see [observability](https://github.com/reeve-iot/reeve/blob/main/docs/operations/observability.md)).

### Health and views

Health and Thread status are published to the distributed cache by the holder only, with a heartbeat so the timestamp measures whether the owner is alive and not how chatty the fabric is. Readers age the stamp against their own clock. The snapshot is versioned, and a reader that does not know the version renders nothing.

Views are built within a 3 s host budget, so they read stored node records and in-memory state only. The firmware section waits at most 1.5 s on the adapter and is not behind the ownership gate, because operations route from any replica.

### Publishing device state

The state poll (every 45 s) and an attribute report publish a source only when its accumulated state, reachability or name differs from what was last published, or when the next poll would find the last publication within an eighth of the host's stale window. A state push is the only thing that refreshes a device's last-seen, so an unchanged device is re-sent about every 90 s (stale window 120 s) and an unchanged sensor about every 25 minutes (stale window 30 minutes).

While the host reports the adapter session as absent (`NoSession`), the poll, the re-emit passes and the vendor-pack republish send nothing, because the host marks the devices of an absent session Offline and only a report made through a live session may lift that. The adapter announces itself (`matterAdapterStarted`) on every connect. Every announcement, and the first poll tick that finds the session absent, starts a new session. The frames sent meanwhile were dropped, so the plugin forgets what each source was last published with and reads every stored node again before describing it:

- a node that answers is described and reported with what it says;
- a mains node that answers nothing is reported Offline and not described again until it answers;
- a sleepy device that cannot be read is neither described nor reported and stays as the host marked it until it checks in.

While the host cannot say who holds the session (`Unknown`), the poll reads instead of reporting from memory.

A new adapter process holds no subscriptions and no vendor schema. The owner re-subscribes every stored node and pushes the schema again, so sleepy devices are briefly unavailable after an adapter restart until they check in.

Matter has no unsubscribe, and a subscribe replaces the node's live subscription in the adapter while the device keeps the replaced one until its next report is refused, up to the 300 s maximum interval. So the plugin sends one wildcard subscribe per node per adapter session, whichever path asks for it: a walk, a re-emit pass, the poll's unsettled retry or its stale-subscription check. A further subscribe in the same session is sent only when the last one is at least 5 minutes old and the node has sent no report within its freshness window; one the host could not deliver does not count. A new session, after an adapter announcement, a command-plane reconnect or a host-reported session loss, needs a subscribe at once; a pass that was walking when the session changed subscribes its remaining nodes in the new session, so the pass the change left pending does not subscribe them again. A manual resync walks every node but does not subscribe one that is reporting or was subscribed less than 5 minutes ago in this session. An ICD Check-In says the device holds no subscription with this controller, so it replaces the subscription under its own 60 s throttle. A poll tick that finds a fleet-wide re-emit pass walking the stored nodes leaves the nodes to that pass instead of reading them a second time.

The adapter serves the operations to one node one at a time, so a read or subscribe to a node that does not answer holds the operations to that node behind it until it times out, and the ones that waited more than 10 s are refused. The re-emit pass and the poll therefore walk the nodes known to be unreachable, those without an address since the adapter last reported one or in their read backoff, after all the others. A node that stops answering reads is unreachable and gets a per-node backoff capped at 15 minutes. A poll of a node reads its clusters one after the other and stops for that tick at the first `peer_unreachable` (the peer does not answer) or `not_ready` (the adapter's controller is not up yet) answer, so a stored node without an endpoint interview that does not answer costs one read, not one per mapped cluster. A node that is stopped this way is still polled, under its backoff, and its endpoints are still reported offline. ICD nodes failing reads are expected to be asleep and are not marked offline. While push is fresh, the poll still does a real read every 4 minutes, so a physical setpoint change reaches the UI.

## Fabric store

Node records live in plugin object storage under an instance prefix (`matter/{instanceId}/...`) with a node-id index. The store keeps records in memory, so a report or a poll does not read and decrypt the stored record.

- Every local write updates or evicts the entry. A record written through another replica's store is noticed by a revalidation that asks storage for each record's stamp and re-reads only the ones that moved. The state poll forces it every tick, and any other lookup does it once an entry is 30 s old, so a lookup can be that far behind another replica's write and is for reading only.
- A change is a merge onto the current record (`UpdateNodeAsync`). The stamp is checked before the merge and again before the write, a record this store has held that is gone is not recreated, and a write that threw may still have landed, so the cache vouches for neither side.
- A record the index names but storage will not return is surfaced and logged once per change, because the commissioned device would otherwise vanish from every operator surface. An unreadable index reads as empty, which looks like an empty fabric, so it is reported too.
- Persisted DTO fields are trailing and optional. Endpoint-folded button ordinals are stored sorted and explicitly, so routing survives a restart.
- Stopping the plugin drops the cache.

## Commissioning

The commission device action is a two-step config flow: a form with an optional node label and the setup payload (an 11-digit numeric code or an `MT:` QR URI), plus an SSID and passphrase for Wi-Fi devices. The payload and the passphrase are `Sensitive`: the host masks them and neither is logged or echoed. The plugin validates a manual code client-side and accepts a QR payload as is.

Commissioning runs on the plugin object, not on the flow, because the host rebuilds the flow object on every submit but keeps the plugin object ([action-flows.md](./action-flows.md)). `MatterCommissioningRuns` keys runs by config-flow id and keeps a finished run for 10 minutes: a poll that finds nothing arms a new run, so forgetting a finished run early would pair the device a second time. Pruning never drops the flow being asked about, and a newer run supersedes only runs of the same owner. The run starts with the plugin's lifetime token, never with `Task.Run`.

After the device has joined the fabric, any failure is a bookkeeping failure, and the operator is never told to reset a device that is already commissioned. Failure text is built from the typed code and the adapter's redacted message.

### Stopping a pairing

The plugin stops a pairing when the host ends the commission flow (abort, timeout, expiry or a failed step) and calls the flow-end hook, when the same user starts a newer commission flow (another user's pairing is left alone), or when nobody has polled the run for 150 s. The 150 s rule exists because the hook is told nothing when the client simply goes away, such as a closed tab or a locked phone, and is only best-effort when the host stops or a replica is lost. The pairing would otherwise run to the adapter's 180 s deadline.

The plugin records the adapter command's id against the flow id before it sends the command, in the distributed cache (the instance's object storage when the cache is not granted), and clears it when the command ends. A hook that lands on the replica holding the run stops that run. A hook on another replica reads the record and sends the cancel for that one command, and never names a command of another flow. A hook that lands before the run has armed leaves a tombstone, and the run stops without sending the command. The host never calls the hook after the plugin's own `Finish` or `Error`.

Every stop sends `matter.command.cancel` and keeps waiting for the adapter's answer: `canceled` if matter.js could stop, or a normal success if the device had already joined. matter.js can abort only until the secure session with the device is up, and the adapter ignores a cancel that arrives after the pairing ended.

### Removing a device

Removing a device's last source in Reeve decommissions its node. The plugin implements `IDeviceSourceRemovalHandler`: when no remaining source belongs to the node, it sends `matter.decommission`, clears the node from its store and audits `matter.node.removed` with reason `source_removed`. When the adapter does not drop the node, the node stays on the fabric and the audit entry is `matter.node.stays_on_fabric`. The host calls it once, off the request, bounded to 30 s. The plugin's own budget under that is 24 s, and the decommission waits at most 15 s.

When the adapter cannot be reached or refuses, the node stays on the fabric. The plugin logs it, audits `matter.node.stays_on_fabric` and keeps no queue. The source reappears at the next re-emit, and the operator removes the device again. If the adapter dropped the node in the meantime it answers `unknown_node`, and that retry clears the node. A node the adapter dropped without the device's confirmation is removed from Reeve as well, and the device needs a factory reset.

A node's identity (VendorID, UniqueID) is read with three attempts and linear backoff, because a sleepy Thread ICD needs more than one, and repaired by a throttled backfill that merges only identity fields onto the current record. A device re-paired under a new node id keeps its logical identity. A device cannot hold two certificates on one fabric, so a stored node with the same UniqueID as a freshly commissioned node is the same device after a reset, and the old node is stale whether or not it was recently alive. The plugin does not wait for the old node to look dead. Whenever a node's identity resolves, at commissioning or in a later identity backfill, only the node commissioned latest among those whose UniqueIDs are equal character for character is kept and every earlier one is evicted: the adapter forgets the node (`matter.node.forget`, which deletes the peer locally and ends its sessions and subscriptions) without sending `RemoveFabric`, the plugin drops it locally, and the kept node takes over its effective device id when it has no logical identity of its own. A node being commissioned is the newest by definition, so if a stored node with the same UniqueID is recorded as commissioned later, because the host clock went back, nothing is evicted, a warning is logged and the operator removes the stale device with Remove device. A spec-violating clone that reports a UniqueID of a node on the same fabric is therefore not removed from the fabric and appears as a single device. When the adapter does not forget the node, the old device stays: the adapter is not ready, it does not answer within the bound, it refuses (`forget_failed`), or it is too old to know `matter.node.forget`. In each case the plugin does not retry, and the operator removes it with Remove device; the new node works as a separate device meanwhile. The operator's label is written to `BasicInformation.NodeLabel`, truncated to 32 UTF-8 bytes, and to the fabric label.

## Device actions and flows

The plugin registers the device actions `identify`, `decommission`, `fabric-reset`, `share-device` ([share-device-window.md](./share-device-window.md)), `manage-admins` and the firmware update action. Each asks which device with a select of the commissioned nodes, listed as "name (node id)". Only Remove device also has an optional "Node ID not listed" field for a node the adapter holds and the store does not. The plugin sends `matter.decommission` for that id and refuses it, changing nothing, when the adapter answers `unknown_node`. Remove device of a listed node is refused, leaving it listed, when the adapter did not confirm dropping the node (the adapter may still drop it afterwards, so the operator runs Remove device again): it could not be reached, did not answer in time, or answered `decommission_failed`. The device stays listed, so the adapter never holds a node Reeve has forgotten, and the operator retries once the adapter is up. The node is removed locally when the adapter confirmed the removal, answered `remove_pending` (it dropped the peer but the device did not acknowledge) or answered `unknown_node`.

Two repair flows exist. `matter_import_thread_network` imports a hub's Thread network again after the stored one went stale ([thread.md](./thread.md)). The other, `matter_restart_adapter`, does not restart the adapter: it tells the operator to restart it and records the audit entry `matter.adapter.restart_requested`. No re-commissioning is involved: after the adapter's first word the plugin restores the imported Thread network and reads Basic Information from the commissioned nodes, and raises the `matter_fabric_unverified` issue when none answers (clearing it when one does). The holder replica does this once per adapter process and on the first announcement of each plugin session. A repair flow starts only from an issue that names it. The issues the plugin raises are listed in [issues and metrics](../operations/issues-and-metrics.md).

There is no repair flow for a single node. A device whose capabilities changed is re-read with Reeve's own Rediscover device action, and a node whose credentials are corrupt is removed with Remove device, factory-reset and paired again. The plugin raises the `matter_node_exposes_no_device` warning, scoped to the node with subject `matter-node:<decimal>`, for each commissioned node that exposes no usable Matter endpoint. It clears when the node gains a device or is removed. An empty bridge needs child devices paired through the bridge manufacturer's app first.

A node the adapter reports in `matterNodeReachability` but the store does not list is unlisted. It is left from a removal that never reached the adapter, or from a duplicate evicted by an older version. A node becomes unlisted only when two consecutive state-poll sweeps both find it absent from the node index (so a record that does not read still counts as listed) while the adapter keeps reporting it between them and the first of those sweeps was at least 90 s earlier. A change of sweep ownership forgets that history. A node being enrolled, a node a sweep still listed (a removal made through another replica) and the first sweep after this replica became owner never qualify. From then on reachability reports, ICD Check-Ins, subscription frames and granted intervals of an unlisted node create no reachability state, warning latch, first-unresolved stamp or health entry. The plugin logs one warning when the node becomes unlisted and raises one `matter_node_unlisted_in_reeve` warning for it, subject `matter-node:<decimal>`, which says to use Remove device with "Node ID not listed". The subjects are kept in a ledger in plugin storage, so a restart carries the node and its issue over, and a raise or clear that failed is retried by the next sweep. The Matter status page lists the node under "Held by the adapter, not listed in Reeve" and not under "No operational address". A node leaves the set, and its issue clears, when Remove device addresses it (whichever replica serves it, including an `unknown_node` answer), when enrollment saves it, when a sweep finds it in the store, or when the adapter's reachability frames have omitted it for 5 minutes; an adapter outage does not count towards the 5 minutes. The plugin never decommissions or forgets an unlisted node by itself. A sweep that cannot read the node index collects nothing.

### Diagnostics

`IPluginDiagnostics` exposes the fields below. The meter `Reeve.Plugins.Matter` exports three metrics, listed in [issues and metrics](../operations/issues-and-metrics.md#metrics).

| Field | Meaning |
|---|---|
| `fabricId` | The fabric's human-readable label, always `Reeve`, once a fabric exists. The cryptographic fabric id is never surfaced |
| `commissionedNodeCount` | Number of commissioned Matter nodes |
| `threadSource` | `none`, `dataset`, `imported` or `border-router`; null before the first heartbeat. A heartbeat without `source` is dropped with a warning and changes nothing. A value the plugin does not know is shown as unrecognised, does not degrade health, and blocks importing and forgetting a network like a configured source |
| `threadTransport` | How the adapter reaches the border router (`rest`, `https`, `proxy` or `ssh`); null for any other source |
| `threadError` | Why a configured source is unusable; null while usable |
| `threadBorderRouterStatus` | `online` or `offline` for `border-router`; `none` for every other source; `unknown` before the first heartbeat |
| `lastEventAt` | Timestamp of the most recent adapter event, or null |
| `otBrPosixVersion`, `networkName` | Read from the Thread status heartbeat |

## Discovery and mapping rules

The [cluster mapping reference](../reference/matter-cluster-mapping.md) holds the tables. These are the rules that the tables do not show.

### Device type first

The Descriptor `DeviceTypeList` entry decides the shape before the cluster ladder, because OnOff plus LevelControl would read as a dimmable light whatever the endpoint declared. Utility device types (Bridged Node, Power Source, OTA) say how an endpoint is reached, powered or updated, never what it is, so behind a bridge the real type follows Bridged Node. The state path classifies with the same function as discovery, because the backend keys state off the discovery descriptor.

### The battery of a node

A node has one battery source: a Power Source cluster that carries battery attributes and sits on endpoint 0 or on a Power Source endpoint (the common product shape is an application endpoint plus a Power Source endpoint). A Power Source endpoint lists the Power Source device type and otherwise only utility device types other than Bridged Node, and its only mapped cluster is Power Source. Endpoint 0 wins when both exist. A node where a bridge is seen, meaning an Aggregator on any endpoint or any bridged endpoint, has no utility battery source and its endpoints keep their own behaviour. When several Power Source endpoints carry a battery, the lowest `Order` attribute wins, then the lowest endpoint id, the rest are ignored and the walk logs a warning.

The source's battery goes to the application endpoints that do not carry a Power Source of their own. For a source on endpoint 0 that is every application endpoint. For a source on a Power Source endpoint the cluster's `EndpointList` decides, after the source's own endpoint and endpoint 0 are removed from it: when endpoints remain, only the application endpoints among them are targets, even when none was readable in this pass, and when none remain (an empty list, or the SDK's list holding only its own endpoint) the source powers the whole node and every application endpoint is a target. A bridged child keeps its own Power Source.

A Power Source endpoint is never a device. The Endpoints view lists it as `power-source`. Reports of the Power Source cluster from the source endpoint, whichever endpoint that is, update the targets. The walk reads every endpoint before it places one, so a source found on a later endpoint reaches the devices before they are published.

The source endpoint survives a restart in two places. The stored endpoint interview of a Power Source endpoint is kept next to the application interviews. The reconnect from stored interviews recognises it, never re-emits it as a device, retires a device an older build left for it, and rebuilds the targets from a live read of the cluster, again when the endpoint the checkpoint remembers is not one of the stored sources. A Power Source endpoint that answers without a battery, or a battery that powers none of the application endpoints once every one of them has answered, leaves the node settled with no battery target; a walk in which an application endpoint did not answer proves nothing about where the battery goes and leaves the node unsettled. The node record carries whether the walk that produced its stored interview read every endpoint (the optional `walkComplete` member); a reconnect that finds no target settles the node only when it is true, and otherwise walks the node again first, which also covers a record written by a build that did not know the member; one that does not answer during the reconnect, from the stored interviews or in the full walk the reconnect runs, keeps the node unsettled until it does; after commissioning or a PartsList change the battery appears at the next reconnect. The retry is the state poll's unsettled re-emit scope, every 45 seconds for at most 20 passes, not a fast retry. A Power Source endpoint the device no longer lists in its PartsList is dropped from the stored endpoint interviews, so it cannot keep a node unsettled. When a node has targets and exactly one stored Power Source endpoint but the remembered source is endpoint 0, the source is re-pointed to that endpoint without a read. A node an older build stored with the Power Source endpoint among its application endpoints loses it from that list on the first reconnect, so the state poll no longer reads it. The checkpoint carries the source endpoint per node in the optional `batterySourceEndpoints` member, written only for a source that is not endpoint 0; its absence means endpoint 0, and a build that does not know the member skips it when it reads the checkpoint.

### No fabrication

An unmapped enum ordinal yields null and the raw ordinal stays in the snapshot. Volume and zoom percent need the device's published ceiling. Concentration units convert only within a kind. Raw `matter_cluster_*` blobs never reach end-user devices.

### A mapping declares only what the node exposes

Dual setpoints appear only when both exist, child lock only with `KeypadLockout`, and `HardPrivacyModeOn` (a physical shutter) is read-only. PTZ appears only with the node's own limits, and open enums only with tokens (an empty one renders as a free text box). Switch event types come from the Switch `FeatureMap`, and no or an unrecognised `FeatureMap` advertises all five. A colour-temperature-only `ColorControl` routes colour commands away from hue, saturation and XY. Thermostat system modes are narrowed to the supported ones, and if only "off" survives the data is malformed and the full list is used.

### Robotic vacuum (device type 0x0074)

Only the device type can map it, and each verb is gated on the cluster that carries it. Identify is mandatory on the device type and not gated, because gating it would make `locate` flicker on re-emit paths. Mode ordinals are vendor-assigned, so modes are matched by tags (run mode) or label (clean mode), and a tag with `MfgCode` is the vendor's own namespace. Settings (rooms, clean mode) are sent before the verb, because a verb first leaves the robot on its previous settings and the change is then refused as invalid in mode. Beside a verb that leaves the robot mid-run (pause, return to base, or start that resolves to resume) the settings are withheld, and beside `stop` they are sent after the halt. Rooms are resolved by name against `SupportedAreas` at send time and never cached. A request that names rooms the device no longer lists is refused whole, and an empty `NewAreas` is never sent beside a verb, because robots read it as the whole home. Duplicate names disambiguate by `AreaId`. Refusals ride a delivered, successful invoke, so the status is read from the response. Room renames republish the descriptor, because allowed values travel with discovery only.

### Strips and folds

Several on/off endpoints on a non-bridge node become channels of one switch device. A fold changes only on a walk that reached a verdict on every listed endpoint, so a partial walk never turns a strip into one channel. Strip state is held until every channel has a value, because the host replaces state wholesale and has no "unknown". Scene-controller buttons fold into one aggregate, and the button ordinal is the index in the sorted endpoint list, persisted.

A strip's source id is `{nodeId}:{lowest endpoint}` and each endpoint is a channel numbered by its endpoint id. The descriptor carries one replacement for each endpoint other than the lowest and the previous lowest (old source `{nodeId}:{endpoint}`, old channel 1, new channel the endpoint id) so the host moves references. The lowest endpoint keeps its source. If that endpoint is not 1, the host ignores replacements from the reporting device's own source, so a reference to its old channel 1 needs repair. When the lowest endpoint changes, the strip moves to the new lowest endpoint's source and one replacement per surviving channel rekeys the old strip device, which the plugin does not remove.

The routing in memory and the fold in the store (`FoldedSwitchEndpoints`) are written together by one function, for discovery, reconnect, a `PartsList` change and a Rediscover alike. If the store cannot be written, routing follows what the host holds and the next walk writes the store again. A switch's report waits while the store cannot say whether its node has a strip. A first fold whose store write failed, followed by a restart and a partial walk, is published per endpoint until a complete walk folds it again.

One physical device is one Reeve device wherever Reeve's closed device vocabulary can hold it, which is a composition. The group is the unit: on a node without a bridge all application endpoints, behind a bridge each Bridged Node endpoint with the endpoints its own `PartsList` names (read in the same Descriptor read the walk already makes for the endpoint). The bridge's own endpoints and an endpoint that two bridged nodes both name are not grouped. A measurement endpoint (its own mapping is a Sensor, no manufacturer cluster) joins the first device of its group that can hold a reading it brings, tried in endpoint order with the group's non-Sensor devices before the Sensor devices formed so far. `MatterComposition.Decide` is the pure decision. "Can hold" is never a table: it maps the device's own endpoint with the candidate reading added and compares the two mappings, ignoring unmapped properties. Strips, scene-controller buttons and Power Source endpoints are settled before and outside it, and a single-channel switch that is a strip candidate is never a target.

The composition is stored with the node as one record per composed device (anchor endpoint, and for each member the clusters it contributes; an older record that held a thermostat fold is read as the equivalent composition). The anchor keeps its source id and its descriptor names every member's old source in its replacements, on every publish, so the host retires the member's device, keeps its history and moves its references; the plugin never deletes it. Discovery and state follow the same composition: a report of a contributed cluster from a member endpoint updates the anchor's accumulator and re-emits the anchor's state, any other report from a member is dropped, and the state poll reads a member's contributed clusters into the anchor. A member that was a battery target hands that role to its device. A walk, a reconnect re-emit and a `PartsList` change read the current record; a replica trusts its copy for the store's revalidation interval and then rereads it, which means a peer's change can take up to two intervals to show. A partial walk keeps the stored composition as the last complete walk left it. The [mapping reference](../reference/matter-cluster-mapping.md#measurement-endpoints-of-one-physical-device) describes what the operator sees.

### Walks

`PartsList` is walked up to a ceiling of 1024 endpoints, and the rest is reported rather than read. Two slow empty endpoints in a row mean the node is gone and end the walk. A `ServerList` change triggers a debounced full re-interview, and `PartsList` bursts coalesce over 5 s. Neither may be awaited on the serialized ingest pump, because that would deadlock it. A zero-cluster result means every probe timed out and keeps the last classification instead of downgrading to Unknown.

The ceiling raises the `matter_parts_list_past_walk_ceiling` issue naming the node and the count, and a later list that fits under it reads the rest and retracts the issue, as does removing the node. A dynamic `PartsList` diff counts an endpoint as new only when it falls inside the walked prefix, so a list past the ceiling does not re-walk the node on every subscription prime. An endpoint without a reading is not treated as gone: its device, stored interview and Endpoints view entry stay as the last reading left them. A folded scene controller is republished only by a walk that reached a verdict on every listed endpoint.

### Camera

Slots are declared only when the node exposes the attribute. Streams are read from `CameraAvStreamManagement` attributes 15 (video) and 16 (audio), with field 0 as the id, and a viewer's session names the `LiveView (3)` stream, or the first stream when none has that usage. See [camera-stream-allocation.md](./camera-stream-allocation.md).

### Endpoints view

The Endpoints view takes its values from the replica's own accumulator without a live read, within the 3 s view budget. Its header says whether the replica holds the adapter session or a copy from the owner, and whether the copy is complete. Each node shows the time of its last report, and there are no per-attribute timestamps. A replica that cannot hold values prints `Values are shown by the owner replica.` and no values. Raw values are the stored JSON, bounded and escaped for display, and text a device words (names, URLs) is shown as code so it cannot turn into a link. Only attributes the model table lists are rendered, so octet strings, records, lists of records and fabric-sensitive attributes are not, and neither are the `AccessControl` and `GroupKeyManagement` clusters. A cluster with hidden attributes says `Not shown: N attributes (lists, records, raw bytes or restricted)`, counted against what the replica holds. A list shows at most 10 entries, the page at most 3000 value rows, and a node with values past that says `and N more values of this node are not listed`.

### Vacuum room requests on a replica

A request naming rooms is translated against the `SupportedAreas` list of the ServiceArea cluster, which a replica reads the way [Commands on a replica](#commands-on-a-replica) describes. When that list is still absent after the read, the request does not reach the wire and is refused as not translatable. A room list the translator withholds on purpose, either mid-run or empty beside a verb, is not counted as unserved and does not make the command fail.

### Bridged devices

A device behind a bridge is keyed by node and endpoint. The plugin reads only `NodeLabel`, `ProductName` and `Reachable` from the bridged device's BridgedDeviceBasicInformation. Its vendor, serial number and unique id are ignored on purpose: identity and duplicate detection are resolved on the root node only, so a bridged device whose endpoint number changes is a new device.

## Firmware updates

The controller is the OTA Provider. The device pulls the image over BDX and verifies the vendor signature itself, and an update starts only on an explicit operator action. The stock matter.js manager is wrapped with two changes: the availability check obeys `MATTER_SOFTWARE_UPDATE_CHECK` (`off` keeps the obsolete-image sweep and the operator's own check working), and every status change is mirrored out before the stock path removes the queue entry.

- A terminal status removes the queue entry, so the phase an update ended in is recorded as an outcome. Byte counters are read only while a BDX session lives, and matter.js emits no status change while blocks move, so the poll read is the only place counters exist. Outcomes are process-scoped.
- An operator cancel is reported as cancelled although the stack signals a failure. Once the device holds the image and has begun writing it, withdrawing consent cannot call it back, and the result says the device flashes anyway.
- matter.js records consent before deciding the node cannot take the update, and the operation is not transactional. A refused start therefore withdraws consent, because otherwise matter.js's own periodic check would re-queue and install unattended.
- Absence from the availability map means "no update known": newest, nothing published, not yet checked, ledger unreachable, no free space, the running version unreadable, or an image already held that is no longer newer. An empty answer is probed (ledger reachability under a short deadline, volume free space) to say why. `not_applicable` means no OTA Requestor or no live subscription, and the second is the ordinary cause.
- A stored image the operator placed is theirs to keep. The stock obsolete-image sweep is private to matter.js and is re-implemented against the public API.
- The flow's tick is paced for minutes, because BDX over Thread is slow and has no deadline of its own. The form submit has a 30 s host budget that must not be overrun: an abandoned submit leaves the start delivered while inviting a second consent, so the confirm step waits only for what the budget leaves after reserving the audit write.
- The ledger is queried over HTTPS with a short deadline instead of undici's 5-minute default.

## Vendor packs

A vendor pack teaches the plugin a manufacturer's own clusters. The [vendor pack reference](../reference/vendor-packs.md) holds the format and limits. This is how the plugin handles them:

- The replica holding the `vendor-pack-fetch` lease fetches what is due, either when a source is due (the tick runs every 5 minutes and a source is refetched after 24 hours) or through the Refresh vendor packs action. The action forces a pass on the lease holder and reports what each source answered, and on a replica without the lease it fetches nothing and says so. A conditional request costs one `304`. A pass stops starting new sources after 4 minutes (a request in flight finishes), and a lease lost mid-pass is not re-acquired.
- Every replica reloads from storage and compiles for itself, which is safe because the compiler is pure and deterministic. Only the session owner loads the schema into the adapter (`matter.vendor-schema.load`; the plugin serialises its own loads). A load the adapter refused or never answered is retried by the tick every 15 minutes.
- The plugin remembers which schema the adapter holds, tied to an epoch that moves whenever it cannot vouch (new adapter process, rebind, session on a peer), so a restarted adapter always gets the load again. Refused clusters ride a successful load. An empty schema before the first rebuild means "nothing read yet" and does not clear what the adapter holds.
- A pack may extend Reeve's model but never contradict it. A field the standard mapping published stands, and a standard cluster id in a pack is refused. Vendor prefixes above matter.js's limit, attribute and command suffixes outside the accepted ranges and struct field ids above `0xDF` are refused per cluster. Profiles chosen by a node's selector value must agree across endpoints. A device-less endpoint whose Descriptor never answered could be a second lamp, so an ambiguous binding is withheld rather than attached by array order.
- Packs are untrusted data, never code. Bundles are addressed by SHA-256 and shared, so a superseded bundle is deleted only when no stored pointer names it. The ETag covers `pack.json` only.

## Deliberate limits

- One fabric per plugin instance. Separate trust boundaries for separate households would need multi-fabric support, which does not exist.
- Not a Matter bridge. The controller commissions and controls devices and does not advertise itself to external fabrics.
- The controller never advertises over BLE. Only the central half is enabled, so the hub never appears in anybody's pairing list.
- HomeKit and Google Smart Home are separate plugins, and Matter devices do not appear there automatically.
- Bluetooth needs a radio the adapter can reach over the network. With none, factory-fresh devices are paired from a phone or another hub, and this controller takes them over on the network afterwards.
- No Thread radio and no border router. Thread devices need a border router the operator runs.
