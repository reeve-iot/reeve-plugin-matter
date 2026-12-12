# Development

Building, testing and releasing are in [CONTRIBUTING](../../CONTRIBUTING.md). The parts below concern changes to the adapter's images, the pins and the generated model table.

## Tests that read source

A few tests compare two artefacts that must agree, so they read files other than fixtures:

- `test/versionPin.test.ts` and `test/manifestGuards.test.ts` read `Directory.Build.props`, `package.json`, `reeve-plugin.json`
  and the adapter `Dockerfile` (its `USER` and `ENTRYPOINT` lines, and that it sets no `NODE_OPTIONS`). Do not rename the
  `<ReeveSdkVersion>` element, and keep those Dockerfile lines in their form.
- `test/bleProxyTls.test.ts` reads every file under `src/` to make sure none switches certificate verification off.
- `test/e2e/process.e2e.test.ts` reads the module path header that rolldown writes above each module in the bundle it runs, to
  tell matter.js code apart in V8 coverage.
- `test/measurementClusterCoverage.test.ts` reads the cluster constants and the `IsMappedCluster` switch in
  `MatterClusterMapper.cs`.
- The wire twin tests read the JSON under `tests/fixtures/` from both languages. `wire/adapter-error-codes.json` lists the error codes and result strings of commissioning control, decommissioning and firmware updates that the plugin matches on.

## Bumping the Reeve SDK

`<ReeveSdkVersion>` in `Directory.Build.props` pins every Reeve SDK package (`Reeve.Adapters.Protocol`,
`Reeve.PluginAbstractions`). The plugin packer writes each build's `minSdkVersion` as the higher of the committed floor and the
resolved `Reeve.PluginAbstractions`, so the pin is also the host floor: a backend whose SDK is older, or of another major
version, refuses the release at preflight. A bump is a three-place edit:

1. `<ReeveSdkVersion>` in `Directory.Build.props`.
2. `minSdkVersion` in `reeve-plugin.json`. `test/manifestGuards.test.ts` fails when it drifts from the pin.
3. `@reeve-iot/workload-client` in `src/Reeve.Adapters.Matter.Node/package.json` and its lockfile; `test/versionPin.test.ts`
   asserts that it equals the pin.

`PLUGINDEV_VERSION` in both workflows and the `Reeve.PluginDev` `--version` in
[CONTRIBUTING](../../CONTRIBUTING.md#building) move with the SDK: its `pack` writes the manifest's `declared` section and signs
every build with ML-DSA-65.

Pin to a version the backends you support already run. Add a line to the CHANGELOG when the floor rises.

## Regenerating the model table

`src/Reeve.Plugins.Matter/Resources/matter-model.json` is generated from the pinned `@matter/model` by
`test/support/modelTable.ts` and committed. When `@matter/*` is bumped, `test/modelTable.sync.test.ts` fails until the file is
regenerated:

```bash
cd src/Reeve.Adapters.Matter.Node
UPDATE_MODEL_TABLE=1 npx vitest run test/modelTable.sync.test.ts
```

Commit the rewritten file with the bump. In the same change add the new release's `LICENSE` to
`tools/third-party-notices/licenses` as `matter.js-<release>.txt` and remove the old one: the plugin project takes the release of
the Matter data model from the `@matter/main` pin in `package.json`, and its build fails while that text is missing. The generator
never emits an octet string, a record or a fabric-sensitive attribute, so a bump cannot widen what the Endpoints view or a replica
checkpoint carries without it showing in the diff.

## SDK device image

`test/chip/chipImage.ts` pins `connectedhomeip/chip-cert-bins` by tag and digest. Its tags are connectedhomeip commit hashes,
so Renovate cannot order them and the pin moves by hand: take a newer tag from Docker Hub, pull it with
`--platform linux/arm64`, put the tag and its digest in `PINNED_CHIP_IMAGE`, and run `npm run test:chip`. The image is published
for linux/arm64 only. `all-devices-app` in it selects device types at start-up (`--device <type>:<endpoint>`) and accepts
runtime commands on the pipe given with `--app-pipe`, which `ChipDevice.pipe` writes to; which commands a device type accepts
depends on its translators in connectedhomeip `examples/all-devices-app`.

`test/chip/deviceTypes.chip.test.ts` starts every device type of `all-devices-app` on one node, one endpoint per type in table
order, plus an Aggregator with a bridged On/Off Light, because one node commissions and reads in a few seconds where a
container per type would take minutes. Per type it checks the Descriptor against the device type in the Matter model in
`@matter/model`: the server clusters, client clusters and composed device types the type requires. A requirement whose
conformance is `Active` counts only on a node without ICD Management on endpoint 0, and conditional requirements otherwise
(a feature, a network technology, provisional) are not checked. It then reads every cluster of the type's endpoints, runs
Identify where the endpoint has it, and drives the type's command, attribute write or pipe change to the subscription
report the specification says follows. Where the SDK example itself omits something the specification makes mandatory, the
table names it as an SDK deviation and the test fails once the SDK adds it, so the entry can go. A type the model of the
pinned specification does not define gets the reads only, and the test fails once the model defines it.

`test/chip/doorLock.chip.test.ts` drives `chip-lock-app`: timed LockDoor, UnlockDoor and UnboltDoor with their LockState
transitions and LockOperation events, and, through the app pipe, a lock turned by hand, the door position sensor and a
jammed bolt alarm.

`test/chip/switchAndSmokeEvents.chip.test.ts` drives `chip-all-clusters-app`, started with a General Diagnostics enable key:
through the app pipe a latching switch, a long press and a double press of a momentary switch and a multi-press of an action
switch, with the Switch events and CurrentPosition reports in the order the specification gives, and, through TestEventTrigger,
the Smoke CO Alarm smoke and CO alarms with their events, expressed state and AllClear. `all-devices-app` registers no
test event trigger for its smoke and CO alarm and offers no switch command but the doorbell press, so those scenarios need
this app. `test/chip/lifecycle.chip.test.ts` has two scenarios on an `all-devices-app` on/off plug-in unit. "Reachability across a container
stop and restart, where only a sustained subscription reports itself live again" stops the container (`ChipDevice.stop`) and starts it again with its stored fabric: the adapter answers
`peer_unreachable` and lists the node as not reachable, and once the adapter reports its subscription live again
(`matterSubscriptionEstablished`) the first operation succeeds. "Restart with persisted KVS, where the device resumes the
subscription the adapter still holds" kills the container (`docker kill`, which models a power loss and keeps the KVS), starts it again and, without
subscribing again, waits for the device's StartUp event to arrive through the adapter's subscription, checks the fabric and the OnOff value survived, and checks that a
device-side change reaches the subscriber and an operation succeeds. The suite requests a 10 s max interval. The stop scenario proves the sustained subscription: the operation sent while the container is stopped waits for matter.js's 90 s connection timeout, so the outage outlasts the client timeout, the adapter replaces its subscription, and the suite goes red without `sustain`. The kill scenario passes with or without `sustain`; it proves that the adapter accepts the device's resumption of the subscription it still holds, as the kill is short enough that the device resumes the subscription the client still holds.

`test/chip/multiAdmin.chip.test.ts` commissions a second administrator through the adapter. `ChipTool` starts `chip-tool` from the
same image in its own container on the host network with its own storage directory, and runs `dbus-daemon` and `avahi-daemon`
(publishing disabled) in that container, because `chip-tool` resolves devices through Avahi. The adapter opens an enhanced
commissioning window on an `all-devices-app` plug-in unit; the suite waits for the AdministratorCommissioning WindowStatus
report, pairs `chip-tool` with the manual code, and waits for the report that the window closed again. A toggle from `chip-tool`
reaches the adapter as an OnOff report. The scenario is one ordered test, as each step needs the one before. `ChipTool` bounds every command with `timeout` inside the container, so a timed-out `chip-tool` does not keep running. An unfiltered read of OperationalCredentials lists both fabrics in full (no field of the
fabric descriptor is fabric-sensitive in the specification), while a fabric-filtered read by `chip-tool` lists one. The adapter then
sends RemoveFabric for the second fabric, whose NOCResponse carries StatusCode OK and the removed FabricIndex: CommissionedFabrics drops to one, `chip-tool` is refused with `No shared trusted root`,
and the adapter still receives reports. The adapter has no defined behaviour for the reverse case, another administrator removing
the adapter's own fabric, so no scenario covers it.

`test/chip/thermostat.chip.test.ts` drives `thermostat-app`, which has no app pipe and no temperature sensor, so its
LocalTemperature stays null: system mode and heating setpoint writes inside and outside their limits, SetpointRaiseLower, the
dead band between the heating and cooling setpoints in Auto, presets and schedules, with the Thermostat events that follow.
The specification leaves a write that would break the dead band either refused or met by moving the cooling setpoint, so the
test accepts both and checks the band holds. A setpoint write that leaves the null ActivePresetHandle as it was still raises an ActivePresetChange event from null to null in the pinned SDK, which the
test records as a deviation; the specification raises the event only when the handle changes. `test/chip/roboticVacuum.chip.test.ts` drives `chip-rvc-app`: run and clean
mode changes with their ChangeToMode statuses, Pause, Resume and GoHome, and, through the app pipe, a stuck robot, the
charger and the Service Area progress of a run over two selected areas. The app sends the robot to its charger whenever the
run mode returns to Idle and refuses a new run until it docks, so each test first settles it on the dock.

`test/chip/airPurifier.chip.test.ts` drives `chip-air-purifier-app`, an Air Purifier composed of an air quality sensor, a
temperature sensor, a humidity sensor and a thermostat: fan mode, percent and speed settings with the values the Fan Control
cluster derives from each other, Step, and the HEPA filter's ResetCondition. `test/chip/waterHeater.chip.test.ts` drives
`matter-water-heater-app`: its modes, Boost and CancelBoost with their events, and, through General Diagnostics
TestEventTrigger with the enable key the suite starts the app with, a tank installed, heated and partly drawn off. Both
suites read every attribute each cluster lists in its AttributeList. These examples answer FAILURE to some of those reads,
on Identify and Thermostat, and the suites name the affected clusters as SDK deviations, as they do for a cluster the
example omits or a value outside its constraint, so a test fails once the SDK fixes one and the entry can go.

`test/chip/microwaveOven.chip.test.ts` drives `chip-microwave-oven-app` through SetCookingParameters and AddMoreTime, inside
and outside their limits, and the Operational State commands; the example does not count its cook time down, so a run ends
only on Stop. `test/chip/evse.chip.test.ts` drives `chip-evse-app` through test event triggers for the installation, the
vehicle plugging in, asking for charge and leaving, and a ground fault, with the timed Energy EVSE commands between them and
the session events they raise.
`test/chip/energyGateway.chip.test.ts` drives `chip-energy-gateway-app`, an Electrical Energy Tariff, through test event
triggers that update and clear its price, grid conditions, tariff, meter identification and metered quantities.
`test/chip/electricalProtection.chip.test.ts` reads `chip-electrical-protection-app`, whose device types and clusters the pinned
specification model does not define yet, and checks that every 64-bit value of those unknown clusters reaches the rig
exactly.
`test/chip/closure.chip.test.ts` moves `closure-app`, a Closure with two Closure Panels, through latching, opening,
stopping, panel targets and steps, and calibration. `test/chip/litIcd.chip.test.ts` checks `lit-icd-app`, an ICD that
can run with a long idle time: it runs short idle until a client registers for its Check-Ins, and once it runs long idle
the controller registers itself. That test comes last: once the node idles in that mode, the controller waits for its next
Check-In before it reaches the node again. `test/chip/litIcdCheckIn.chip.test.ts` starts the app with a 20 s idle mode, makes it forget its persisted subscriptions
across a restart, and follows the Check-Ins, the one subscription the controller establishes on the wake and the registrations
the device drops with the fabric.
`test/chip/fabricBridge.chip.test.ts` checks `fabric-bridge-app`, an Aggregator that synchronizes fabrics, through the
Commissioner Control request, approval and commissioning window. With no second fabric to synchronize it bridges no node.
Some apps read their standard input and stop or flood their own event loop once it ends, so every device container keeps
its standard input open. `chip-bridge-app` has no suite: on an arm64 runner it abandons the controller's first read after
commissioning when it fails to encode an attribute, without a report or a status, and commissioning is aborted.
`test/chip/tv.chip.test.ts` checks `chip-tv-app`, a Casting Video Player with a Speaker and Content Apps, through media
playback, channel, target, input and output changes, key input, URL launch and the speaker level. The app runs an
interactive shell and exits when its standard input closes.
`test/chip/camera.chip.test.ts` checks `chip-camera-app` with its GStreamer test video and audio sources through the
adapter's camera handlers: stream allocation from the camera's published capabilities, the offer, the camera's Answer and
candidates arriving at the controller's WebRTC requestor endpoint, trickled candidates, and the end of a session. Its
viewer is a WebRTC peer in the test process (`werift`) that receives the H264 and Opus packets, so the suite proves
media arrives, not only that signalling completes. The viewer uses no STUN server, so only host candidates are
exchanged. Commissioning and streaming take seconds, under emulation too.
`test/chip/ota.chip.test.ts` runs the adapter as OTA Provider against `chip-ota-requestor-app`, started with the vendor and product
id of the image the container ships (`/root/apps/ota-requestor-app.ota`, software version 2, which is the requestor binary itself)
and `--autoApplyImage`. The rig installs the production provider (`installOtaProvider`) with the DCL services offline, so the suite
reaches no network, and puts the image in its store as a ledger download would (mode `prod`). The suite then goes through the
plugin's own commands: `matter.ota.check`, `matter.ota.start` (which announces the provider to the requestor), `matter.ota.status`.
It checks the ACL entry that lets the requestor reach the provider, QueryImageResponse with a `bdx://` URI naming the controller,
the whole image over BDX, ApplyUpdateResponse Proceed, the requestor's UpdateState, UpdateStateProgress, StateTransition and
VersionApplied reports through the adapter's subscription, the restart into the new image (the app `exec`s the downloaded binary
inside the same container and keeps its KVS, so the node stays commissioned and its subscription continues without a new
established frame) and SoftwareVersion 2. The ledger outcome `done` also resolves when the node's StartUp event reports the
new version before NotifyUpdateApplied arrives, so the suite reads the requestor's log for the provider's SUCCESS answer to
NotifyUpdateApplied.

`MATTER_CHIP_CAPTURE_DIR=<directory> npm run test:chip` writes one file per suite into `<directory>`. Each entry is the root
endpoint or a device (an endpoint and its descendants): every cluster read, and every subscription report and event the run
received for those endpoints, in order. Commissioning reads every cluster, so the subscription's priming report brings no
attribute data, only the events the device buffered since boot; the reports are the changes the run caused. A suite that
failed, or ran only some of its tests, refuses to write its file. `tests/fixtures/chip/` holds these captures for the pinned
image, for tests that map SDK device data; regenerate them with the image pin. Certificates, unique ids and times differ on
every run. Integers outside the safe range of a JavaScript number are read and written exactly. What describes the host the device shares its network with, its interfaces, network names, traffic counters and the Wake On LAN addresses,
is left out.

`ChipCaptureMappingTests` in the plugin tests feed each capture to the plugin's discovery offline, one node per device,
with the root endpoint's `PartsList` narrowed to that device's endpoints. A table names the Reeve devices each capture must
become, and a capture without a row fails, so a new capture needs a decision. Every command a discovered device declares is
then sent, and anything that reaches the fake adapter must be a command in the cluster's `AcceptedCommandList` or an
attribute in its `AttributeList`.

## Images

Both images build from `src/Reeve.Adapters.Matter.Node` on `node:26-slim`; the build commands are in
[CONTRIBUTING](../../CONTRIBUTING.md#building). A C++ toolchain exists only in the builder stage.

The adapter image runs one ESM file, `main.mjs`, that rolldown bundles from `src/main.ts` and every dependency
(`rolldown.config.ts`). It ships no `node_modules` except `ssh2` and its dependency closure, which the `borderRouterSsh` source
loads at runtime, on first use, from beside the bundle. matter.js's Bun SQLite driver is replaced by a stub in the bundle, since a
Bun builtin cannot load under Node. The runtime stage checks that the bundle refuses an empty configuration and that `ssh2`
resolves from the bundle's directory.

`@stoprocent/noble` is an optional dependency, and npm drops a failed optional package while reporting success, so the proxy's
Dockerfile ends the install with a hard check that the compiled `noble.node` and its HCI binding exist. The adapter reaches
Bluetooth only over the network and its bundle contains no noble.

The `reeve-epskc` helper in `native/reeve-epskc` is compiled in the adapter image's builder stage against a pinned
ot-commissioner, on both amd64 and arm64. See its [README](../../src/Reeve.Adapters.Matter.Node/native/reeve-epskc/README.md).

`CMakeLists.txt` passes `-Wno-error=array-bounds` to the `mbedtls`, `mbedx509` and `mbedcrypto` targets of the pinned
ot-commissioner on every architecture, so a `-Warray-bounds` warning in the mbedtls sources stays a warning instead of failing
the build under `-Werror`. The mbedtls sources are untouched.

Both images carry their third-party notices; how they are generated and what makes a build fail is in
[THIRD-PARTY-NOTICES.md](../../THIRD-PARTY-NOTICES.md).

## Plugin OCI artifact

The plugin ships as an OCI artifact the backend installs. `reeve-plugindev pack` publishes the plugin, removes the assemblies the
host provides (the host-shared list of the SDK: `Reeve.PluginAbstractions`, `ReeveWorkflow.Abstractions`, `Reeve.Contracts`,
`Reeve.Adapters.Protocol` and `Microsoft.Extensions.Logging.Abstractions`) and stamps the build into `reeve-plugin.json`. The
release workflow pushes the result with the Reeve plugin media types. The host loads the shared SDK assemblies from its own context and everything else
through `AssemblyDependencyResolver`, which needs the `.deps.json` that `<EnableDynamicLoading>true</EnableDynamicLoading>` on the
plugin `.csproj` makes the build emit. Keep it.

The publish also writes `THIRD-PARTY-NOTICES.md` into the layer, from the packages the layer ships and the works the plugin
project declares.
