# The adapter

`src/Reeve.Adapters.Matter.Node` is the `matter-adapter` workload: a matter.js controller that speaks the workload-gateway session plane. The image runs it as one bundled ESM file, unprivileged as uid 1000 behind `tini`, on the host network. It opens no radio. The plugin side of the conversation is in [plugin.md](./plugin.md), and the rules that apply to both are in the [architecture overview](./README.md).

## Process lifecycle

`src/main.ts` wires everything, and the order matters.

- The bootstrap config is loaded and validated before matter.js is imported. A missing gateway URL or workload token, or an unknown value for a strict setting, fails by variable name and exits 78. The matter.js module graph is imported lazily after the first successful handshake, so a refused configuration never pays for it.
- The adapter connects through `@reeve-iot/workload-client`, which owns HELLO, heartbeat, ack and de-duplication, backoff with jitter and snapshot-on-reconnect. After every connect the adapter pushes an empty snapshot, a positive statement that it knows of no devices, which clears stale backend state. Custom `dataKind` frames are legal only after the snapshot went out, so storage hydration and the first health frame wait for it.
- The controller is built inside the storage bootstrap, before storage counts as bootstrapped, so a controller that fails to start takes the store's retry path instead of the adapter reporting Online while every operation answers `not_ready`. Until the controller exists, `cluster.read` (like the other operations that need it) answers the `not_ready` error code, pinned to the plugin by `tests/fixtures/wire/cluster-read-error-codes.json`; the plugin's startup fabric verification runs only after the started announcement, and treats `not_ready` as not-yet. Hydration runs once per process, because a reconnect must not discard diverged in-memory state, and retries on a 10 s timer as well as on handshake. A shutdown or a permanent identity mismatch does not re-arm it.
- A failed attempt unwinds in reverse so the retry starts from nothing. The controller owns a fixed UDP port (default 5550, `Matter__ControllerPort`, 0 for ephemeral) and nothing sets `SO_REUSEADDR`, so a failure that left the port open would fail every later bind. A previous BLE central is closed first, because the proxy has one client slot.
- A write that cannot land exits 75 (`EX_TEMPFAIL`). A configuration refusal exits 78, including an mDNS subnet that matches no interface. An unhandled rejection is logged. An uncaught exception exits 70, except during shutdown, where it does not turn a clean stop into a crash.
- Whether the controller accepts inbound sessions or only starts them is fixed by matter.js when the network opens. Changing it restarts the process (exit 75) after a 2 s wait, so the operator's response can reach the plugin first. Inbound sessions are needed only for cameras.
- Shutdown runs in a fixed order: close subscriptions, close the node (it may still talk BLE), close BLE, flush the store while the socket is up, then send the Offline frame directly on the transport. The bounded steps add up to 22 s, and the orchestrator's stop grace has to exceed that (see the [deadlines table](./README.md#deadlines-that-must-stay-ordered)). `publishHealth` only enqueues and `client.stop()` does not drain, and a debounced commit that never fires would be a lost commissioning.
- Health is one channel, so the operator sees the most severe reason (an unpersistable store outranks "no ops implemented"). It heartbeats every 30 s as `adapterType: "matter"` and reports public values only (the compressed fabric id, 16 hex characters). The heartbeat default must equal `deployment.workloads[0].health.heartbeatSeconds` in `reeve-plugin.json`.
- HELLO announces two independent version contracts. `protocol` is the session-envelope range (version 1, `minSupported` 1). `apiSchema` is the plugin-to-adapter command contract, passed through from the environment because the backend decides which pair it expects. Do not raise `minSupported` while the platform's protocol is 1: the gateway rejects a floor above its own protocol at HELLO, and the update health gate needs compatibility with the running module as well as the next one.

## The session plane

Operations ride `COMMAND` and `COMMAND_RESPONSE` frames with `CommandKind` set to the operation name. Streaming data rides `DATA` frames whose `dataKind` is a free string (`matter*`), which keeps the top-level frame-type enum closed. The kinds live in `MatterAdapterSessionFrames` (`Reeve.Matter.Protocol`) and are mirrored in `src/protocol/matterSessionFrames.ts`, and the twin tests assert set equality.

- Commands, plugin to adapter and correlated (25 kinds): `matter.discover`, `matter.commission`, `matter.commission.by-address`, `matter.decommission`, `matter.node.forget`, `matter.cluster.read` / `write` / `invoke` / `subscribe`, `matter.fabric.reset`, `matter.commissioning.open-window` and `revoke-window`, `matter.thread.get-dataset`, `set-network`, `read-shared-dataset` and `list-sharing-code-offers`, `matter.ota.available` / `check` / `start` / `status` / `cancel`, `matter.camera.provide-offer` / `provide-ice-candidates` / `end-session`, and `matter.vendor-schema.load`.
- Data, adapter to plugin and uncorrelated: `matterClusterSubscribeEvent`, `matterClusterEvent`, `matterSubscriptionEstablished`, `matterSubscriptionKeepAlive`, `matterThreadStatus`, `matterBleProxyLinkStatus`, `matterIcdCheckin`, `matterNodeReachability`, `matterAdapterStarted`, `matterCameraSignal` and the adapter `health` frame.
- Reverse RPC, adapter to plugin: `matterKvRequest` as a `DATA` frame, answered by a `matter.kv.response` command. This is how the adapter borrows the plugin's storage.
- Control, plugin to adapter: `matter.command.cancel` names a running command by its correlation id. Only commissioning can be stopped.

### Interceptor and lanes

The session client's receive loop awaits the command handler inline, so a slow command (a pairing) blocks the loop and with it the storage reply the pairing is waiting for. Two mechanisms break that deadlock:

- A transport interceptor consumes selected frames below the session client: storage replies and control commands that steer a running command. Interceptors never throw, a throwing one counts as "not consumed", and unparseable frames are passed on. The reply kind of a reverse RPC goes in `ReverseCommandKinds`, never in the handler list.
- A long-command dispatcher takes slow commands off the loop and runs them in lanes. A lane runs one command at a time in arrival order. Lanes, and every command left on the client's loop, run beside each other, so what may overlap is decided by the state a command touches.

| Command | Lane | Shared state | Must not overlap | Enforced by |
|---|---|---|---|---|
| `matter.discover`, `matter.commission`, `matter.commission.by-address` | `pairing` | the controller's one commissioning slot, the BLE central, the fabric a new node joins | each other, a fabric reset | the lane queues them, and a reset stops and drains the lane first |
| `matter.fabric.reset` | `fabric`, and holds `pairing` | the fabric and every peer | any pairing, a decommission, another reset | it aborts what runs or waits in `pairing`, waits for it to end and holds both lanes until it answers, so a pairing sent behind it starts on the reset fabric |
| `matter.decommission` | `fabric` | the peer set and the fabric-composition report | a fabric reset, another decommission | the lane |
| `matter.node.forget` | `fabric` | the peer set and the fabric-composition report | a fabric reset, a decommission, another forget | the lane |
| `matter.ota.check` | `ota` | the software-update manager | another check | the lane |
| `matter.thread.read-shared-dataset`, `matter.thread.list-sharing-code-offers` | `threadSharing` | the mDNS offer cache and one ePSKc session to a hub | each other | the lane |
| cluster operations, commissioning-window open and revoke, camera, `ota.available` / `start` / `status` / `cancel` that name a node | node lane (one per node id) | one node | commands to the same node, which run in arrival order | the lane; a command that waited more than 10 s is refused `busy`, and a lane holding 256 commands refuses new ones |
| every other kind (`thread.get-dataset`, `thread.set-network`, vendor schema, a command naming no node) | client loop | memory | each other, as the loop serves one at a time | the client's receive loop |

A slow cluster operation on an unreachable node delays only the commands to that node; commands to other nodes run concurrently. The plugin walks the nodes it knows to be unreachable last and subscribes each node once per adapter session, which keeps the queue behind such a node short.

#### Pairing and reset

A pairing past the secure session with its device cannot be stopped, so a reset waits for it and then deletes the node it added. If the plugin's await runs out first, the operator is told the reset may still be waiting for a pairing. The stored fabric record is left as it was, and running the action again settles it, because a second reset on a reset fabric is safe. `matter.discover` is preempted by a reset but cannot be stopped; the plugin does not issue it in normal operation.

#### Queued pairings

A cancellable command that has waited in its lane for 20 s is answered `busy` at that moment, while the pairing ahead of it still runs, and is never started. The by-address path reads `busy` as a failed pairing, and the reason is in the plugin's log.

#### Session loss

When the session drops, a running pairing continues and answers on the new session. Every running command in another lane is aborted. A command that had not started never starts and is answered `session_lost` on the new session's first frame, so the plugin does not wait out its await. The new session gets a fresh de-duplication window.

#### Frame size

Above 1 MiB queued, attribute reports retain only their most recent value. The host closes the whole session on an inbound frame over 1 MiB, so vendor-schema answers are bounded at the adapter's door. The plugin never sends a command frame above 4 MiB less 256 KiB (`MaxCommandFrameBytes`).

## Storage

matter.js persistence is a `ReeveKvStorageDriver` over a `MemoryStorageDriver`. Reads never touch the network and are served from memory. The wire sees one load at start, one save per burst of writes that changes what the plugin holds, and a `check` every five minutes that writes nothing, which lets a stale process that has nothing to save still learn it lost the store.

- The whole store is saved one second after matter.js writes (a 1 s debounce) and only when the content differs from what the plugin holds. The `GeneralDiagnostics` operational-hours counter and a new value of an attribute already held in the peer attribute caches do not trigger a save by themselves. They go out with the next change that does, and at shutdown. A cache context or an attribute that appears for the first time is saved at once.
- A pairing answers success only after the store holding the new peer is saved, and waits while a save keeps failing transiently. If the store has become unwritable, the pairing answers `commission_failed` naming the node, because the paired device holds the fabric and the adapter loses it on restart.
- A save carries the store JSON gzip-compressed, then base64, and a load also reads an uncompressed store. A save whose base64 would leave less than 16 KiB of the host's 1 MiB frame is not sent. The store is then treated as unwritable and the adapter exits 75.
- Every save names the generation it expects and the writer. A conflict from a different writer stops the adapter with exit 75. A conflict whose stored writer id is the adapter's own is a save that landed with a lost reply, and is adopted.
- On the plugin side the storage object is `Sensitive`. The plugin never echoes a request, because it holds key material, and its handler never throws.
- matter.js blobs and firmware images live on the cache volume. If the configured path is not writable, the adapter falls back to an ephemeral directory with a warning, and firmware images do not survive a restart.

## Identity and fabric

The controller node id and the `reeve-matter` storage namespace are constants. The identity is read back from the running node once at bootstrap, and the fabric summary is refreshed on every health publish. The plugin verifies at startup that the commissioned nodes answer. A fabric reset removes every peer and the fabric from the running controller and forgets the nodes, and the next save persists the emptied store. The adapter keeps running.

## Wire value rules

### 64-bit ids

JavaScript numbers and the session client's serializer round node ids above 2^53, and a C# `ulong` will not bind a string under the payload options. Inbound payloads go through a pre-pass that rewrites integer literals above 2^53 into quoted strings, in the envelope and in nested `valueJson` and `commandJson`. Outbound `DATA` envelopes are serialised by a hand-written emitter (`dataEnvelopeJson`, `matterValueJson`) that writes bigints as integers, refuses payloads where it and `JSON.stringify` would disagree and bounds nesting depth, because the values come from devices the adapter does not control. Payload parsers expose only the keys of their request list, and field bounds mirror the C# records.

### Absent versus null

Optional values matter.js did not decode are omitted. An `undefined` list element is an error, since omitting it would shorten the list. NaN and Infinity are refused, since `null` would bind to a nullable C# field and read as "no value". Camel-case wire names are not transformed.

- One attribute's encoding failure must not lose the whole cluster read. A model field the data model does not name keeps its numeric name. A bitmap is the one type whose JSON form is a number but whose matter.js form is a flag object, and bits the model does not name are refused on write.
- Byte strings that identify things, such as the `BasicInformation` `UniqueID`, are lowercase hex with no prefix.

### Secrets

Commissioning errors pass through a redactor on the failure path of the commissioning family. It strips digit runs, because a rejecting library quotes its input, and takes the passphrase and the Thread dataset (hex) explicitly. The matter.js log bridge caps the level as a security control and drops any line that mentions a known secret key name. Read-payload capture is off by default and never captures clusters that could carry credential material.

- Error text leaving the adapter is the message only. The cause chain is read only to replace a bare `AbortedError` with the unreachable peer's own fixed text.

## Reading and writing the data model

Writes and invokes are encoded against the Matter data model (`TlvOfModel`), not hand-written codecs, and the adapter adds no validation of its own: constraints, string length and enum membership are matter.js's checks.

- A cluster, attribute or command the model does not carry is refused on the write path. A read survives an unmodelled attribute.
- Encoding resolves against the standard model plus loaded vendor clusters, and a response is reshaped in the scope its elements were resolved in, so a vendor load during an invoke cannot reshape it. Invoke responses need the response schema.
- Commands marked `L` (large payload) travel over TCP only. The adapter states the large-payload intent explicitly because matter.js skips its own inference for such entries.
- A refusal says why only through the cluster-specific status code, because the global status reads `FAILURE`. The adapter carries the cluster's code as a token (`BUSY`, `PAKE_PARAMETER_ERROR`, `WINDOW_NOT_OPEN`), or as a number when the model does not name it, so the plugin never decides on prose.
- Reads use `includeKnownVersions: true`. `OperationalCredentials` is the one cluster read without fabric filtering, since a fabric-filtered read of a fabric-scoped attribute returns only the accessing fabric. The priming read after commissioning is the full wildcard, so that matter.js builds the whole structure.

## Commissioning (adapter side)

- The setup payload is decoded locally rather than through matter.js's `pairingCode` option, which reads manual codes only and gives discovery no discriminator, so every device in pairing mode would get a PASE attempt. The adapter commissions from the passcode and the discriminator (the long one from a QR payload, the short one from a manual code). The vendor and product ids of a QR payload are not used, because a shared window's QR names the sharer's. A QR payload describing several devices is refused. A manual code carries no capabilities, so it is never treated as Bluetooth-only.
- The discovery deadline sent is 180 s, which covers a BLE-to-Wi-Fi switch or a Thread join. Commissioning by address connects to a known `IP:port` with the numeric passcode, validates the port (1 to 65535) and sends no network credentials, because the device is already on a network.
- Wi-Fi SSID and passphrase are both or neither. The Thread dataset is read fresh for each commissioning, at the network stage. A Thread-only device with no dataset to give is refused at the network stage on a BLE channel with `thread_dataset_unavailable`.
- Attestation: in `production` mode the adapter registers the DCL certificate service. Otherwise local checks run but the PAA trust store is skipped. The default is the permissive mode.
- Only the commissioning itself is inside the try block. The post-join `identify` and bookkeeping are outside it, so a device that joined is never reported as a failed commissioning. A stopped attempt ends `canceled` unless matter.js failed a post-PASE step, whose cause is kept. The scan is stopped explicitly after a commissioning ends.
- A failed commissioning answers a code of its own when matter.js names the cause:

  | Code | matter.js error | Meaning |
  |---|---|---|
  | `wrong_passcode` | `PasscodeMismatchError` | the device answered PASE and refused the setup code |
  | `device_not_found` | `DeviceNotDiscoveredError` | nothing advertising the code was found before the deadline |
  | `no_discovery_transport` | `NoDiscoveryTransportError` | no scanner for any transport the code names, typically a Bluetooth-only device with no BLE source |
  | `fabrics_full` | `MaximumCommissionedFabricsReachedError` | the device holds as many fabrics as it supports |

  A discovery error under a failed commissioning step is the operational reconnect after PASE, so it stays `commission_failed`. matter.js keeps looking for another device with the same discriminator after a refused code, so `wrong_passcode` arrives at the deadline rather than at once. The codes are pinned to the plugin by `tests/fixtures/wire/commission-error-codes.json`.
- Other failures are `thread_dataset_unavailable` and `ble_radio_not_powered` (a Bluetooth-only device while the proxy's radio is definitively unusable). The codes the plugin acts on are held in `tests/fixtures/wire/adapter-error-codes.json`, which both the C# and the TypeScript tests read.
- Decommission removes the node through `RemoveFabric`. The adapter waits 10 s to reach the device and otherwise deletes the peer locally. The plugin waits longer than that: 15 s when a device's last source is removed, 20 s in the Remove device action and 30 s for the bare command. An unconfirmed removal is not a success, because the device still holds this fabric and needs a factory reset (`remove_pending`).
- `matter.node.forget` deletes the peer locally and ends its sessions and subscriptions without sending `RemoveFabric`, so the device is left alone. The plugin uses it for a stored node that a freshly commissioned node replaces; an unknown node answers `unknown_node`, which the plugin counts as released.

## Events

Matter events carry a device-side `eventNumber` that re-subscribing replays. The controller keeps a delivery floor per node, so a replay never buries an event that failed to reach the plugin. Before the floor is read, the controller drains the delivery answers already owed for that node, bounded, because the sink's socket write carries no abort. Event reports with no number are never treated as replays.

## Subscriptions, ICD check-ins and reachability

- Subscribe is single-flight per scope and terms: a second caller joins the in-flight establish and can never reject or evict it. Commands to one node reach the handler one at a time, so the join covers only overlapping calls; a subscribe that arrives after the first one established replaces it. Keeping to one subscribe per node per adapter session is the plugin's job. Live subscriptions are tracked so shutdown can close them.
- The adapter's own subscription is a sustained matter.js subscription (`sustain: true`): the adapter keeps it alive across the loss of the peer instead of reporting the loss and waiting for the plugin to subscribe again. The contract, by case:

  | Case | What the adapter does | What the gateway and plugin see |
  |---|---|---|
  | First subscribe | Returns once the subscription is live. A peer for which matter.js holds no session, no address and no reachable service is refused at once as `peer_unreachable`, with a warning, so it does not hold the client loop. A peer with a route that is not live within 30 s ends the attempt and answers `peer_unreachable`; nothing keeps retrying for a peer that never answered. The 30 s cover the priming report as well as reaching the peer | The command answer, then one `matterSubscriptionEstablished` |
  | Device reboots, keeps its persisted subscription and resumes it before the client times out | matter.js accepts the publisher's report on the known subscription id | Reports continue on the same subscription, starting with the device's StartUp event; no new established frame |
  | Device reboots and does not resume, or resumes after the client timed out | After the liveness timeout (derived from the granted max interval) matter.js probes the peer, opens a new CASE session when the probe fails and subscribes again, retrying with its own backoff | Silence while the peer is gone, then one `matterSubscriptionEstablished` with the new subscription id and the priming reports; the plugin's reachability view (`matterNodeReachability`) follows the peer |
  | Transient network loss | Same as a reboot without resumption: the subscription is replaced after the liveness timeout, or continues when the publisher's report arrives first | Same as above |
  | Max interval expires with no report from the publisher | The client subscription is dropped locally and replaced as above | Keep-alives stop; then an established frame |
  | The peer's address changes (mDNS) | matter.js closes its client subscriptions and the sustained subscription re-establishes as above | Silence, then an established frame |
  | The device reboots to apply an OTA update | A device that resumes its subscription within 30 s of coming back is handled as the second row: reports continue on the same subscription, starting with the StartUp and VersionApplied events. Otherwise matter.js closes the peer's client subscriptions after that grace and the sustained subscription re-establishes as above. A device that opens no session within 3 minutes of the time it was allowed to apply has its subscriptions closed at that deadline instead. This applies only when this provider allowed the apply; an update applied through another provider falls under the other rows | No established frame, or silence and then one |
  | ICD check-in | The sustained subscription of a sleeping LIT peer waits for the peer's Check-In when it believes the peer asleep, and subscribes again by itself after it. The `matterIcdCheckin` frame carries `subscriptionReestablishing`, true when a sustained subscription of that node is not live. The plugin subscribes again under its own throttle only when it is false, because a Check-In while the adapter believes a subscription live proves the device lost it. A peer in SIT mode that sends Check-Ins is retried by the sustained subscription on its own backoff of up to 1 hour and a Check-In does not shorten it, so the node stays without push events for up to that long; the plugin does not step in, and the warning below is what the operator sees if it repeats | One established frame per wake; a replaced subscription and an established frame when the plugin had to subscribe |
  | A replacing subscribe, node removal, decommission, fabric reset, shutdown | The sustained subscription is closed and its retry loop ends | Nothing further for that scope |
  | A replacing subscribe that is refused while the peer is down | The earlier subscription stays and keeps its place; its re-establishments still produce established frames | Nothing for the refused command except the `peer_unreachable` answer |

  Operations (read, write, invoke) on a peer that has been offline longer than matter.js's 90 s connection timeout fail at once as `peer_unreachable`, because matter.js refuses to wait for a peer it has long counted as lost. They succeed again as soon as a session exists, and the sustained subscription is what opens it, so the established frame is the moment from which the first operation succeeds.

  The plugin therefore needs no recovery path of its own for the restart of a device whose subscription was live once: its stale-subscription check covers an adapter restart, which starts with no subscriptions, and a subscription that stays silent without the adapter noticing. A node that was never live, for example a device still booting when the host starts after a power cut, is refused, at once when matter.js has no route to it and otherwise after 30 s. The plugin subscribes it again from its stale-subscription check once the refused subscribe is 5 minutes old, or later when the node is in its read backoff, which is capped at 15 minutes. Events the plugin could not receive while the gateway session was down are replayed at the plugin's next subscribe command, and a sustained re-establishment asks for the events above the highest number the subscription itself processed.
- matter.js auto-subscription stays on but is narrowed to endpoint 0 (BasicInformation, ICD management and the OTA requestor state) plus the BasicInformation events, because matter.js registers sleepy-device check-ins only while its own subscription is active. The adapter's own subscription covers everything else, so each peer holds two. When the adapter replaces its subscription it closes the old one locally, and the device drops the old id on its next report.
- Sequence numbers are adapter-scoped and monotonic, with one counter per data family. A keep-alive is an empty report on the same subscription. The publisher's final max interval (SubscribeResponse field 2) is recorded; it differs from the 300 s the controller requests and differs on every ICD. `minInterval` is at least 1 because the SDK rejects 0.
- A Check-In message is the one moment a long-idle ICD (sleepy) device is reachable. The adapter forwards `matterIcdCheckin` with the ICD counter, and the plugin resubscribes under its own 60 s throttle instead of the poll's 5 minutes. Three Check-Ins in a row, each at least 60 s after the last and none followed by a report or an established frame from the node, escalate to a warning, whether the plugin subscribed or left the subscribe to the adapter. For LIT peers that matter.js will not register because the peer's declared specification version predates 1.4.0, the adapter registers itself, once per process per node. Decommissioning removes the fabric from the device, and the device drops that fabric's registrations with it, so the adapter sends no UnregisterClient.
- Node reachability (`matterNodeReachability`) is pushed on a timer with, per peer, whether matter.js holds an operational address, whether it holds a session and the last persisted IP. A sleeping ICD and a device that lost its Thread network fail every read the same way, so the plugin needs address knowledge to tell them apart. Every field is nullable, and null means "not reported". An empty address cache is evidence only when the node is also silent.
- DoorLock lock and unlock, the Closure commands and every EnergyEvse command are timed invokes with a 10 s window.

## The model table

The plugin names clusters and attributes, decodes enum values and bitmaps and decides which attributes the Endpoints view may show from `src/Reeve.Plugins.Matter/Resources/matter-model.json`. The file is generated from the `@matter/model` version the adapter pins (see [regenerating the model table](../development/README.md#regenerating-the-model-table)). The generator never emits an octet string, a record or a fabric-sensitive attribute, so a version bump cannot widen what the view or the replica checkpoint carries without showing in the diff.
