# Changelog

All notable changes to this project are documented in this file. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project uses [Semantic Versioning](https://semver.org/).
The plugin, the `matter-adapter` image and the `reeve-ble-proxy` image are released together under one version.

## [Unreleased]

## [2.9.2] - 2026-12-28

### Fixed

- A light that Matter types as a colour temperature light no longer offers a colour, and its colour control disappears after the update, so automations that set a colour on it need another action.

## [2.9.1] - 2026-12-28

### Fixed

- Setting a colour works on a light that takes colour only as X/Y, or only as hue and saturation.

## [2.9.0] - 2026-12-28

This release needs a host with SDK 1.17.0 or a later 1.x. The first Reeve that provides it, shows the turns of a dial
and offers them to automations is 1.7.3. Reeve 1.7.2 and older refuse this release and keep the plugin they have.

### Added

- Scroll wheels on rotary remotes work. Each wheel is one dial that raises `dial.rotated` with the number of steps and
  the direction while it turns, and its push keeps the button events. The remote also shows which dial was last used.

### Changed

- **A remote with scroll wheels changes its channels.** The three buttons of each wheel, one per direction and one for
  the push, become one dial, so a remote with three wheels shows three dials. An automation on one of the rotation
  buttons stops matching: set it up again with the dial and its `dial.rotated` event, whose `Steps` is positive
  clockwise. Automations on the push keep working. A remote already paired is read again after the update, at the latest
  when it is used, see [Upgrading](docs/operations/upgrading.md#scroll-wheels-on-rotary-remotes).
- The plugin, the adapter's `@reeve-iot/workload-client` and the `Reeve.PluginDev` tool move to Reeve SDK 1.17.0, and
  `minSdkVersion` is 1.17.0.

### Fixed

- A button pressed more than three times in a row, or a multi-press that counted nothing, no longer raises
  `button.singleClick`.

## [2.8.0] - 2026-12-23

### Changed

- The plugin, the adapter's `@reeve-iot/workload-client` and the `Reeve.PluginDev` tool move to Reeve SDK 1.14.1, and
  `minSdkVersion` is 1.14.1. It needs a host with SDK 1.14.1 or a later 1.x.

## [2.7.0] - 2026-12-23

This release needs a host with SDK 1.13.0 or a later 1.x.

### Changed

- The plugin, the adapter's `@reeve-iot/workload-client` and the `Reeve.PluginDev` tool move to Reeve SDK 1.13.0, and
  `minSdkVersion` is 1.13.0.

### Fixed

- The adapter reconnects sooner after the Reeve backend it was connected to is lost. It gives up a connection attempt
  after 5 seconds, and drops a session on which Reeve sends nothing for 60 seconds.

## [2.6.0] - 2026-12-21

This release needs a host with SDK 1.12.0 or a later 1.x.

### Added

- A Thermostat or Room Air Conditioner is a Climate device. It shows the running state from the thermostat's relay
  bits, the active preset and a choice of the preset scenarios the device supports, and the fan mode of a Fan Control on the same
  endpoint, each only when the device serves it. A preset is offered where its scenario is Occupied, Unoccupied or Sleep.
- A Fan or Air purifier shows and sets oscillating from Rock Support and Rock Setting, and the sleep and natural wind modes from
  Wind Support and Wind Setting.
- A valve can be commanded to opening or closing.
- An endpoint with the Laundry Washer, Laundry Dryer, Dishwasher or Microwave Oven device type is an Appliance device. It shows
  the operational state, phase, remaining time and error, the mode of the device's mode cluster and, where the device has
  On/Off, whether it is on, and it switches on and off, changes mode, starts, pauses, resumes and stops, each only when the
  device accepts it.
- An endpoint with the Water Heater device type is a Water heater device. It shows and sets on and off, the target
  temperature within the device's limits and the mode, and shows the current temperature.
- A Refrigerator, Cooktop or Oven with Temperature Controlled Cabinet or Cook Surface endpoints beneath it is one Appliance
  device with a channel per cabinet or cook surface, each showing and setting only what the cabinet serves: on and off, target
  temperature within the range the device serves, temperature level, and the measured temperature. A dimmable plug shows and
  sets its brightness.
- A refrigerator, cooktop or oven becomes an Appliance device, also without endpoints beneath it: a cooktop or oven that
  serves On/Off shows and sets whether it is on, and a refrigerator with nothing to show stays unmapped. The device that
  was a Switch moves to the Appliance device once, under the same source id. A refrigerator, cooktop or oven endpoint that
  serves its own measurements or operational state is not combined with its cabinets or cook surfaces, so those readings stay.
- A camera shows and sets its light and brightness, from OnOff and LevelControl on the camera endpoint or on a light endpoint beneath it, and declares `camera.doorbellPressed` when a Doorbell or Generic Switch endpoint beneath it or on it exists; a press raises the event on the camera. A light with colour stays its own device.
- A water heater shows and sets boost and its duration where the device accepts the Boost command.
- An endpoint with the EVSE device type is an EV charger device, showing state, charging enabled, charge current limits, session energy and duration, mode, fault, power, energy and state of charge where served, and enabling and disabling charging.
- A Casting Video Player or Basic Video Player is a media player with power, playback state, position, duration, volume and the playback commands the device lists.
- A reading of an endpoint that joins an appliance or a camera and that the device type cannot show, such as its battery, now reaches Reeve as an unmapped property of the joined device.

### Changed

- An Audio Doorbell or Video Doorbell is a Camera device by device type. A Doorbell, Generic Switch or light endpoint beneath a camera or doorbell is part of the camera, so it is no longer a device of its own; Reeve retires the old device and keeps its history, and references to it need repair.
- A refrigerator, cooktop or oven that was published as separate devices, or as a switch strip of its cook surfaces, is one
  Appliance device. Reeve retires the old devices and keeps their history, and the new one starts without history. Scenes,
  automations and other references to the old devices need repair.
- An existing water heater is published as a Water heater device instead of a Climate device, and an existing washer, dryer,
  dishwasher that showed a Switch is published as an Appliance device. Reeve retires the old device and
  keeps its history, and the new one starts without history. Scenes, automations and other references to the old device need
  repair. A microwave oven, and a washer, dryer or dishwasher without On/Off, that showed nothing now appears.
- A Casting Video Player or Basic Video Player that was published as a Switch is published as a media player under the same
  source id, an EVSE that was published as a Sensor is published as an EV charger under the same source id, and a video
  doorbell's Doorbell or Generic Switch endpoint, which an older version folded into the node's button device, is part of
  the camera, whose press is the first event of the press. Reeve retires the old devices and keeps their history, and the new
  ones start without history. Scenes, automations and other references to them need repair.
- A valve no longer declares a stopped state, which Matter cannot do.
- An endpoint with the On/Off Plug-in Unit or Dimmable Plug-in Unit device type is an Outlet device instead of a Switch.
  It shows power, voltage and current from ElectricalPowerMeasurement and energy from ElectricalEnergyMeasurement when the
  device serves them, and the readings of a separate Electrical Sensor endpoint join it. A power strip with a plug among
  its sockets is one Outlet device with a channel per socket. An existing plug is published as a new Outlet device, which starts
  without history, and Reeve retires its Switch device, which keeps it. Scenes, automations and other references to the old
  device need repair. A plug behind a bridge takes the readings of a separate Electrical Sensor endpoint after a Rediscover or
  a change of the bridge's endpoints. A voltage or current member is declared only when the device serves it.

### Fixed

- Matter energy readings are watt-hours. Earlier values were 1000 times too small, so history before the upgrade is on the
  old scale.

## [2.5.0] - 2026-12-20

Built on Reeve SDK 1.10.0, so it needs a Reeve host that provides SDK 1.10.0 or a later 1.x. A backend with an older SDK refuses
the release at preflight.

### Added

- An endpoint with the Air Purifier device type is an Air purifier device instead of a Fan: it holds the fan members, the
  readings of its sensor endpoints, the air quality, and the HEPA and activated carbon filters with their life, change
  indication and reset. The readings of the sensor endpoints of a purifier, and the AirQuality cluster of a separate air
  quality sensor endpoint, now join the purifier.

### Changed

- The plugin, the adapter's `@reeve-iot/workload-client` and the `Reeve.PluginDev` tool move to Reeve SDK 1.10.0, and
  `minSdkVersion` is 1.10.0.
- An existing air purifier is published as an Air purifier device, so Reeve retires its Fan device and keeps its history.
  Scenes, automations and other references to the old device need repair.
- A node with composed devices is walked once after an upgrade, because the plugin records which build decided them; this
  includes bridged nodes that have composed devices. For an air purifier this moves the readings of its sensor endpoints
  onto the purifier: a thermostat beside it loses its current humidity to the purifier, an air quality sensor device beside
  it loses the readings the purifier now shows, and an endpoint whose readings all moved is retired, so references to it
  need repair. A walk that cannot reach every endpoint is repeated on the next reconnect until one completes. A bridged node
  that had no composed devices before the upgrade is not decided again: use Rediscover on it.

## [2.4.0] - 2026-12-20

### Changed

- The readings of one physical device's measurement endpoints join the device that can hold them, reading by reading, so a
  thermostat with a separate humidity endpoint, or a sensor made of several endpoints with different readings, is one Reeve
  device. A thermostat with an endpoint of temperature and humidity becomes a Climate device with the humidity plus a
  Sensor device with the temperature. Every reading that no other device can show as it means on its own endpoint goes
  to a Sensor device, and a reading whose field is already there starts the next Sensor device, so no reading is lost.
  This replaces the thermostat-only fold and also works for each bridged node behind a bridge. With two thermostats the
  first one takes the humidity.
- A device behind a bridge that has no name of its own takes the name of its bridged node.
- An endpoint whose readings all moved to other devices is retired: Reeve keeps its old device and its history, marks it
  as replaced, and does not move its room. Scenes, automations and other references to a retired device need repair.
- After an upgrade, a thermostat whose old fold had dropped a temperature-only endpoint now publishes that endpoint as a
  Sensor device without history. A device that was already paired with a separate humidity endpoint is retired in favour
  of the combined device on the next walk.

## [2.3.2] - 2026-12-20

### Fixed

- A camera's answer that reaches the plugin before the response to the offer is held until the response names its session,
  instead of being dropped. A camera that answered within a few milliseconds never showed a live view.
- The adapter runs ordinary commands on one queue per node, so a node that cannot be reached no longer holds up commands to
  every other node for up to 90 seconds. A command that waited more than 10 seconds for its node is refused instead of
  running after the plugin gave up on it.

## [2.3.1] - 2026-12-17

### Added

- A node the adapter holds but Reeve does not list raises the `matter_node_unlisted_in_reeve` warning, naming the node id
  and Remove device with "Node ID not listed" as the fix, and is listed on the status page under "Held by the adapter, not
  listed in Reeve". Such a node used to log "has no operational address" every 30 to 60 seconds and flicker in and out of the
  status page's "No operational address" table, because every reachability report created state that the next sweep
  forgot.

### Changed

- Remove device of a listed node is refused, leaving it listed, when the adapter did not confirm dropping the node because it
  could not be reached, did not answer or refused; running it again succeeds once the adapter confirms. The node used to be
  removed from Reeve while the adapter kept holding it.
- The state poll stops reading a node's clusters for that tick at the first `peer_unreachable` or `not_ready` (controller not up yet) answer. A stored
  node without an endpoint interview that did not answer used to cost one read per mapped cluster on every probe.

## [2.3.0] - 2026-12-15

Built on Reeve SDK 1.9.0, so it needs a Reeve host that provides SDK 1.9.0 or a later 1.x.

### Changed

- The plugin, the adapter's `@reeve-iot/workload-client` and the `Reeve.PluginDev` tool move to Reeve SDK 1.9.0, and
  `minSdkVersion` is 1.9.0, so the plugin needs a Reeve host that provides SDK 1.9.0 or a later 1.x. The floor follows the
  `Reeve.PluginAbstractions` pin; the SDK's move of `AdapterSecretEncryptor` to X-Wing does not affect this plugin.

### Fixed

- A node is subscribed once per adapter session. The poll's retry of a node that has not settled subscribed it again
  every 45 seconds, and a re-emit pass and the poll both subscribed each node after a reconnect. Matter has no unsubscribe, so each extra subscribe left a replaced
  subscription on the device until its next report. A further subscribe in the same session waits until the last one is
  5 minutes old and the node has sent no report within its freshness window; an ICD Check-In still replaces it.
- A node whose root battery powers no application endpoint, such as the all-clusters app whose application endpoints
  report their own power source, settles once its power source and every application endpoint have answered in one
  walk. It was walked again every 45 seconds for
  20 passes after each start.
- The adapter refuses a subscribe to a node matter.js holds no session, no address and no reachable service for at once
  as `peer_unreachable`, instead of holding its serial command loop for the 30 s establish budget. A node with a route
  that is not live yet still has the 30 s.
- One unreachable node delays the others less. The re-emit pass and the state poll walk nodes known to be unreachable
  after all the others, and a poll tick leaves the nodes to a fleet-wide re-emit pass that is already walking them
  instead of reading and subscribing each one a second time.

## [2.2.0] - 2026-12-14

Built on Reeve SDK 1.6.0, so it needs a Reeve host that provides SDK 1.6.0 or a later 1.x.

### Added

- A Closure (`0x0230`) and a Closure Panel (`0x0231`) are Reeve covers, each endpoint its own. A closure opens, closes and
  stops through `MoveTo` and `Stop` and reports its discrete position and whether it is moving; a panel is positioned
  through `SetTarget` and reports its position, unless it has the Modulation feature, whose position does not run from
  open to closed and is not exposed. Both were absent from Reeve. An endpoint whose first known device type is a closure
  type but whose closure cluster was not read is declared as an unknown device with no typed cover state, not as a window
  covering, and refuses cover commands. A latched closure or panel refuses open, close and a position before the wire and
  asks the operator to unlatch it on the device, since Reeve does not unlatch a closure by itself.
- A Rain Sensor (`0x0044`) reports `sensor.rainDetected` and a Water Freeze Detector (`0x0041`) reports
  `sensor.freezeDetected`, both straight from BooleanState, where they were unknown devices carrying the raw
  `matter_boolean_state` property.
- A Chime (`0x0146`, or a Chime cluster `0x0556` on an endpoint without a camera) is a Reeve chime: `play` invokes
  `PlayChimeSound`, the sound is chosen from its installed sounds and it can be enabled or disabled. It was an empty
  unknown device.

### Changed

- The plugin no longer subscribes a second time on an ICD Check-In when the adapter's own sustained subscription is already
  re-establishing on that wake; the `matterIcdCheckin` frame reports this as `subscriptionReestablishing`.
- The adapter keeps each cluster subscription alive across a device restart or a network loss (a sustained matter.js
  subscription) and reports a `matterSubscriptionEstablished` frame each time it is live again, so a restarted device
  delivers alarms and button events again without waiting for the plugin's stale-subscription check. A subscribe to a
  node that does not answer within 30 s is refused as `peer_unreachable`.
- The plugin, the adapter's `@reeve-iot/workload-client` and the `Reeve.PluginDev` tool move to Reeve SDK 1.6.0, and
  `minSdkVersion` is 1.6.0.
- Internal restructuring of the plugin, with no change in behaviour: the state translator reads sensors, lights, smoke and
  CO alarms, mode lists and camera presets in smaller steps.
- Internal restructuring of the plugin, with no change in behaviour: the Thread status view, the border router view, the
  Thread dataset reader and the Thread network staleness check run in smaller steps.
- Internal restructuring of the plugin, with no change in behaviour: the cluster mapper maps lights, switches, sensors
  and thermostat modes, and the command translator plans vacuum and camera writes, in smaller steps.
- Internal restructuring of the plugin, with no change in behaviour: the value decoder, the access control list reader,
  the name splitter, the service area names, the clean mode tags, the endpoint view and the model table run in smaller
  steps.
- Internal restructuring of the plugin, with no change in behaviour: the vendor pack ZAP parser, registry, binding
  engine, compiler, manifest reader and schema fetch pass run in smaller steps.
- Internal restructuring of the plugin, with no change in behaviour: the fabric store, the commissioning, share and
  admin removal flows, the camera stream allocation and the measurement fold run in smaller steps.
- Internal restructuring of the adapter, with no change in behaviour: the start-up sequence, the BLE proxy start,
  reconnecting, the key-value storage commit, the cluster subscribe handler and the commissioning handler run in smaller
  steps.
- Internal restructuring of the adapter, with no change in behaviour: the value shaping, the TLV naming, the payload and
  value JSON writers and the Thread dataset reader run in smaller steps.
- Internal restructuring of the adapter's test support, with no change in behaviour: the fake BLE proxy radio and the
  model table generator run in smaller steps.
- The cognitive complexity rule (S3776) is on in SonarQube Cloud, and no production method or function in C# or
  TypeScript is above the limit of 15.

### Fixed

- A node evicted as a duplicate of a freshly commissioned one (same BasicInformation UniqueID) is released in the adapter
  too, through a new `matter.node.forget` command that ends its session and cluster subscription without sending
  `RemoveFabric`, so it no longer keeps reading a device Reeve does not list. A device cannot hold two certificates on
  one fabric, so of the stored nodes with exactly the same UniqueID only the one commissioned latest is kept and every
  earlier one is evicted; the kept node inherits the logical identity. A clone that reports the UniqueID of a node on
  the same fabric shows up as a single device. When a stored node looks commissioned later than the node being
  commissioned, because the host clock went back, nothing is evicted and a warning asks the operator to remove the stale
  device. When the adapter cannot forget a node, it stays until the operator removes it with Remove device, and it is
  not checked again.
- A timestamp attribute in the node view (an EVSE's ChargingEnabledUntil, a tariff's StartDate) reads as the time it
  holds, where it was shown thirty years late.
- A Matter speaker appears as a media player with volume and mute instead of a dimmable light.
- A command the device does not list in its accepted commands or attributes is refused before it is sent, with the
  command named. An off-only switch, such as a cook surface, was sent `On` and refused it, and a thermostat without a
  setpoint was written one.
- Live view starts on a camera with the Watermark or On-Screen Display feature. Its video stream allocation left out the
  settings those features make mandatory, and the camera refused it with `INVALID_COMMAND`.
- Live view starts on a camera that sends its `Answer` before the controller has handled the `ProvideOffer` response. The
  answer was refused as belonging to an unknown session, and the viewer never got a picture.

## [2.1.4] - 2026-12-11

No change in behaviour. It needs the same Reeve host as 2.1.0.

### Changed

- Internal restructuring of the plugin: the discovery re-emit across the stored nodes and the status view each run in their
  own component, and the re-emit from a stored interview, the handling of a PartsList change and the battery self-heal on
  reconnect run in smaller steps.

## [2.1.3] - 2026-12-10

It needs the same Reeve host as 2.1.0.

### Changed

- Internal restructuring of the plugin, with no change in behaviour: sending a typed command, mapping an attribute write to
  a command, routing the adapter's data frames, the re-emit after a session is established and the periodic state poll each
  run in their own component.

### Fixed

- A sensor whose battery sits on a separate Power Source endpoint is one device carrying the battery, in place of a sensor
  without a battery plus an unknown device for the Power Source endpoint. The `EndpointList` of the Power Source decides which
  application endpoints get the battery, and its reports update them. The Endpoints view lists the endpoint as `power-source`.

## [2.1.2] - 2026-12-10

No change in behaviour. It needs the same Reeve host as 2.1.0.

### Changed

- Internal restructuring of the plugin: discovery of a node, the periodic state poll and the status view each run through
  their own object in steps, in place of one long method.

## [2.1.1] - 2026-12-10

No change in behaviour. It needs the same Reeve host as 2.1.0.

### Changed

- Internal clean-up of the plugin and the adapter that the code analysis raised: the adapter takes the subscription callbacks as one
  object, the BLE proxy reconnect loop starts through an explicit call, and best-effort failures in the plugin are logged at debug
  level instead of being dropped silently.

## [2.1.0] - 2026-12-08

Built on Reeve SDK 1.4.0. It needs a Reeve host with SDK 1.4.0 support: an older host refuses it at preflight, so upgrade the
backend first, and an automatic update does not apply until then.

### Changed

- Built against the Reeve SDK 1.4.0: `Reeve.PluginAbstractions`, `Reeve.Adapters.Protocol` and `@reeve-iot/workload-client`
  1.4.0. The manifest names its floor `minSdkVersion`, 1.4.0, in place of `minBackendVersion`.
- The release is packed and signed with `Reeve.PluginDev` 1.4.0 and a new ML-DSA-65 publisher key. The signature covers the
  manifest, and a Reeve host that supports SDK 1.4.0 verifies no other kind.
- **`reeve-ble-proxy` no longer runs as root.** The image runs as the user `node` (uid 1000) and holds `NET_RAW` and `NET_ADMIN` as
  file capabilities on the `node` binary. If you run the image with your own flags, drop `--security-opt no-new-privileges`
  (it disables file capabilities, so the proxy cannot open the HCI socket), and make a mounted TLS key readable by uid 1000.
  `deploy/docker-compose.ble-proxy.yml` no longer sets `no-new-privileges` or `DAC_OVERRIDE`.

## [2.0.1] - 2026-12-06

No change to the plugin, the adapter or the proxy. It needs Reeve 1.1.0 or later, like 2.0.0.

### Changed

- The release is packed with `Reeve.PluginDev` 1.3.0, so the packed `reeve-plugin.json` carries the generated `declared`
  section that the Reeve 1.3.0 platform requires to register a native plugin. The source manifest does not carry it.
- The release workflow and the CI pack check assert `.declared.schemaVersion == 1` on the packed manifest.

## [2.0.0] - 2026-12-01

Two security changes that need action from some operators, so this is a major release: it is not applied automatically, and you
approve it by hand. It needs Reeve 1.1.0 or later, like 1.1.0.

### Upgrading

- **`nodeOptions` no longer reaches Node.js.** If you changed it, set the new `maxOldSpaceMb` parameter to the MiB of your
  `--max-old-space-size=N` (or leave it at `0` to keep old space at a third of the container memory limit, as before) and clear
  `nodeOptions`. Until you do, a value of exactly `--max-old-space-size=N` with N from 128 to 8192 is carried over while
  `maxOldSpaceMb` is `0`, and anything else is ignored; either way the adapter warns at every start. The 1.x default,
  `--max-old-space-size-percentage=33`, means the same as `maxOldSpaceMb` = `0` and is accepted without a warning. A later
  release removes `nodeOptions`.
- **`reeve-ble-proxy` over plain `ws://` stops until you choose.** Both ends now default to TLS. Either give the proxy a
  certificate and key (`REEVE_BLE_PROXY_TLS_CERT`, `REEVE_BLE_PROXY_TLS_KEY`) whose subject alternative names hold the host in
  `bleProxyEndpoint`, add a private CA to the host setting `Tls__TrustedCaCertificates` (then restart the host and redeploy the
  adapter), and change `bleProxyEndpoint` to `wss://`; or, on a network you trust, start the proxy with
  `REEVE_BLE_PROXY_TRANSPORT=plain` and set `bleProxyTransport` to `plain`. To go back from TLS to plain later, do the latter; to
  go from plain to TLS, undo it. A proxy already on `wss://` needs nothing. Run the 2.0.0 proxy with the 2.0.0 plugin. Step by
  step: [upgrading.md](docs/operations/upgrading.md#from-1x-to-200).

### Changed

- The BLE proxy link is TLS by default. `reeve-ble-proxy` takes `REEVE_BLE_PROXY_TRANSPORT` (`tls` or `plain`, default `tls`) and
  refuses to start with `tls` and no certificate, or with `plain` and a certificate, instead of serving plain `ws://` when no
  certificate is given. The adapter's new `bleProxyTransport` parameter (`tls` or `plain`, default `tls`) replaces
  `bleProxyRequireTls`, which is no longer read: with `tls` a `ws://` address, loopback included, is not dialled and Repair raises
  `matter_ble_proxy_plaintext_refused`. Both ends log a warning at every start while TLS is off.
- The heap size is the integer parameter `maxOldSpaceMb` (128 to 8192 MiB, `0` for a third of the container memory limit). The
  adapter image starts through `/app/entrypoint.sh`, and the `adapter started` log line reports `heapFlag` instead of
  `nodeOptions`.

### Security

- Arbitrary Node.js options can no longer be given to the adapter. `nodeOptions` was passed as `NODE_OPTIONS`, which Node applies
  before any adapter code runs, so anyone who could edit the workload's parameters could load code with `--require`, `--import`
  or `--eval`, or open a debugger on the host network with `--inspect`. The parameter now reaches only the entrypoint, which
  clears `NODE_OPTIONS`, starts Node with exactly one `--max-old-space-size` flag it builds itself, and logs the names, not the
  values, of anything it ignored.
- The adapter sets `rejectUnauthorized: true` explicitly when it dials `wss://`, so `NODE_TLS_REJECT_UNAUTHORIZED=0` in its
  environment cannot switch certificate verification off, and a test fails if any source turns verification off.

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

[2.1.0]: https://github.com/reeve-iot/reeve-plugin-matter/releases/tag/v2.1.0
[2.0.1]: https://github.com/reeve-iot/reeve-plugin-matter/releases/tag/v2.0.1
[2.0.0]: https://github.com/reeve-iot/reeve-plugin-matter/releases/tag/v2.0.0
[1.1.0]: https://github.com/reeve-iot/reeve-plugin-matter/releases/tag/v1.1.0
[1.0.0]: https://github.com/reeve-iot/reeve-plugin-matter/releases/tag/v1.0.0
