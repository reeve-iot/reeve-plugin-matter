# Matter cluster mapping reference

How Matter clusters become Reeve typed devices, and the unit, scale and enum behind every transform. Discovery lives in `MatterClusterMapper.cs` and live state in `MatterStateTranslator.cs`.

## How the class is chosen

The endpoint's `DeviceTypeList` is checked against the device-type table first, and the first hit over any entry wins. Live state is classified on one device type: the first listed type that is in the table, else the first that is not a utility type (`0x000E`, `0x0011`–`0x0014`, `0x0016`, `0x0019`, `0x0510`). Where that first type is a light, ExtendedColorLight `0x010D` and then ColorTemperatureLight `0x010C` take its place when the list holds them, so an endpoint is classified on the light type that says most about its colour. Only when nothing matches does the cluster ladder decide, taking the highest row the node matches. Device type first matters where clusters mislead: a smart plug exposes the clusters of a light, a pump exposes the clusters of a dimmable light, and a sleepy thermostat, smoke alarm or lock whose defining cluster read timed out exposes little more than an optional temperature or humidity measurement.

When the `Descriptor` read never answers, the single device type recorded at commissioning takes the list's place and the same table applies, because live state has nothing else to classify on.

| Device type | Id | Resolves to |
|---|---|---|
| OnOffLight / DimmableLight / ColorTemperatureLight / ExtendedColorLight | `0x0100`,`0x0101`,`0x010C`,`0x010D` | Light |
| OnOffPlugInUnit / DimmablePlugInUnit | `0x010A`,`0x010B` | Outlet, not a light; see "Outlet" below |
| GenericSwitch | `0x000F` | Scene controller |
| Pump / MountedOnOffControl / MountedDimmableLoadControl | `0x0303`,`0x010F`,`0x0110` | Switch, not a light, even with LevelControl |
| Thermostat / RoomAirConditioner | `0x0301`,`0x0072` | Climate, even when the cluster read timed out |
| SmokeCoAlarm | `0x0076` | Smoke/CO detector, even when the cluster read timed out |
| WindowCovering | `0x0202` | Cover |
| Closure / Closure Panel | `0x0230`,`0x0231` | Cover; see "Closure `0x0104` and Closure Dimension `0x0105`" |
| DoorLock | `0x000A` | Lock |
| Fan | `0x002B` | Fan |
| AirPurifier | `0x002D` | Air purifier; see "Air purifier" below |
| LaundryWasher / LaundryDryer / Dishwasher / MicrowaveOven | `0x0073`,`0x007C`,`0x0075`,`0x0079` | Appliance; see "Appliances" below |
| WaterHeater | `0x050F` | Water heater, ahead of the Thermostat it carries; see "Water heater" below |
| WaterValve | `0x0042` | Valve |
| Speaker | `0x0022` | MediaPlayer, not a light, even with OnOff and LevelControl |
| RoboticVacuumCleaner | `0x0074` | Vacuum |
| Camera / FloodlightCamera / SnapshotCamera / AudioDoorbell / VideoDoorbell | `0x0142`,`0x0144`,`0x0145`,`0x0141`,`0x0143` | Camera, even beside light clusters |
| CastingVideoPlayer / BasicVideoPlayer | `0x0023`,`0x0028` | MediaPlayer; see "Video player" below |
| EVSE | `0x050C` | EV charger; see "EV charger" below |
| Chime | `0x0146` | Chime |

Device types that do not select a class but are read for other reasons: ContactSensor `0x0015`, WaterLeakDetector `0x0043`, WaterFreezeDetector `0x0041` and RainSensor `0x0044` disambiguate BooleanState, and Aggregator `0x000E` marks a bridge hub, so its children are bridged endpoints.

A measurement cluster never decides the class of an endpoint that has an alarm or actuator. The device types for smoke/CO alarms, pumps, valves, relays and fans allow temperature, humidity, pressure, flow, power or air-quality measurement on the same endpoint, so the measurement clusters sit at the bottom of the ladder. The alarm and actuator shapes carry no measurement slots, so such a reading is not published, except the humidity beside a Thermostat (`climate.currentHumidity`) and the CO concentration beside a SmokeCoAlarm (`CoPpm`).

## Cluster ladder

Used when no device type matched. A node implementing several mapped clusters resolves to the highest row it matches, and every measurement row and BooleanState fold into one Sensor.

| Matter cluster | Id | Typed device | Notes |
|---|---|---|---|
| CameraAvStreamManagement | `0x0551` | Camera | an endpoint streaming video whose device type is not a camera one, such as a video doorbell |
| RvcRunMode | `0x0054` | Vacuum | a robot whose device type was not read |
| Chime | `0x0556` | Chime | a chime whose device type was not read. A chime cluster on a camera endpoint stays part of the Camera. See "Chime `0x0556`" |
| OnOff + LevelControl + ColorControl | `0x0006`,`0x0008`,`0x0300` | Light (RGB or CT) | XY/HS → RGB, CT → colour temperature. A ColorTemperatureLight `0x010C` endpoint that does not also list ExtendedColorLight `0x010D` has white only, whatever its FeatureMap offers: discovery declares colour temperature, the `color_temp` mode and no colour, live state publishes `ColorTemperatureMireds` `0x0007` as `color_temp` whatever `ColorMode` says, and a colour command is refused. An endpoint that lists both is an ExtendedColorLight. For every other light, discovery declares colour and colour temperature from the FeatureMap (HS bit 0, XY bit 3, CT bit 4), with both the `hs` and `xy` colour modes declared when it offers either of the two, or from `ColorMode` `0x0008` when the FeatureMap is absent. Live state publishes by `ColorMode`: 0 hue/saturation, 2 colour temperature, and XY for 1, an absent value or any other |
| Thermostat | `0x0201` | Climate | current temp, target temp, system mode and, from `ThermostatUserInterfaceConfiguration` `0x0204` on the same endpoint, child lock; `0x0204` alone does not select a class. See "Thermostat `0x0201`" |
| SmokeCoAlarm | `0x005C` | Smoke/CO detector | see "SmokeCoAlarm" below |
| WindowCovering | `0x0102` | Cover | lift/tilt percent + OPEN/CLOSE/STOP. See "Attributes, enums and commands" |
| ClosureControl / ClosureDimension | `0x0104`,`0x0105` | Cover | see "Closure `0x0104` and Closure Dimension `0x0105`" |
| DoorLock | `0x0101` | Lock | reads `jammed` (LockState 0, NotFullyLocked) / `locked` / `unlocked` / `unlatched`, and `unknown` when LockState is absent or outside 0–3. See "Door lock `0x0101`" |
| FanControl | `0x0202` | Fan | `fan.isOn` (writes FanMode On 4 / Off 0) + `fan.fanMode` `stopped`/`low`/`medium`/`high`/`auto`. A device value On (4) reads `high`, Smart (6) reads null. Any other token is refused and nothing is sent |
| ValveConfigurationAndControl | `0x0081` | Valve | open state, position and open/close commands. See "Valve `0x0081`" |
| OnOff + LevelControl | `0x0006`,`0x0008` | Dimmable light | brightness 0..254 raw, 0–100 % canonical |
| OnOff | `0x0006` | Switch | |
| Switch | `0x003B` | Scene controller | GenericSwitch device type `0x000F`; event types derived from the FeatureMap |
| TemperatureMeasurement | `0x0402` | Sensor (temperature) | measured value in centi-°C |
| RelativeHumidityMeasurement | `0x0405` | Sensor (humidity) | 0..10000 = 0..100 % |
| OccupancySensing | `0x0406` | Sensor (occupancy) | bitmap8 attr `0x0000`, bit 0. Matter has no motion/presence semantic distinct from occupancy |
| IlluminanceMeasurement | `0x0400` | Sensor (illuminance) | log scale, not raw lux |
| ElectricalPowerMeasurement | `0x0090` | Sensor (power); Outlet (power, voltage, current) | see units below |
| ElectricalEnergyMeasurement | `0x0091` | Sensor (energy); Outlet (energy) | `CumulativeEnergyImported` is a struct; field `0` is mWh |
| PressureMeasurement | `0x0403` | Sensor (pressure) | 0.1 kPa, which is 1 hPa |
| FlowMeasurement | `0x0404` | Sensor (flow) | 0.1 m³/h |
| SoilMeasurement | `0x0430` | Sensor (soil moisture) | `SoilMoistureMeasuredValue` `0x0001`, percent, nullable |
| Concentration measurement | `0x040C`,`0x040D`,`0x0413`,`0x0415`,`0x042A`–`0x042F` | Sensor (air quality) | see units below. CO `0x040C` beside a SmokeCoAlarm fills the detector's `CoPpm` instead |
| AirQuality | `0x005B` | Air purifier `airQuality`; on a Sensor the raw property only | categorical enum, see "Air purifier" and "Not mapped" below |
| HEPA / Activated Carbon Filter Monitoring | `0x0071`,`0x0072` | Air purifier | filter life, change indication and the reset command. See "Air purifier" below |
| BooleanState | `0x0045` | Sensor (contact, leak, freeze or rain) | ambiguous — resolved by the endpoint's device type; shares one Sensor with any measurement beside it |
| PowerSource | `0x002F` | (battery enrichment) | half-percents: `BatPercentRemaining / 2`. See "Battery" below |
| BridgedDeviceBasicInformation | `0x0039` | (name + reachability enrichment) | present on endpoints behind an Aggregator (`0x000E`); see "Bridged device names". `NodeLabel` `0x0005`, `ProductName` `0x0003` and `Reachable` `0x0011` are read; vendor, model and serial are not |

Read-once identity and utility clusters on the root endpoint are never mapped to a device: BasicInformation `0x0028` (read for `VendorID`, `ProductID` and `UniqueID`), ICD Management `0x0046`, AccessControl `0x001F` and OperationalCredentials `0x003E`. Descriptor `0x001D` is read on every endpoint to drive classification and contributes no device field. A bridged device's reachability comes from its `Reachable` `0x0011` reports.

Anything else is dropped, and an unmapped cluster never reaches a device as an opaque `matter_cluster_0xXXXX` blob. A cluster worth keeping travels as a named unmapped property instead: `matter_air_quality_enum` for the AirQuality enum, `matter_battery_percent` and `matter_battery_low` for PowerSource on the Light, Switch and Outlet shapes (which have no battery slot), and `matter_boolean_state` for a BooleanState the endpoint's device type does not disambiguate.

## Units and scales

| Source | Raw unit | Transform | Canonical |
|---|---|---|---|
| LevelControl `CurrentLevel` `0x0000` | ZCL level 0..254 | ×100/254 | % |
| ColorControl Hue / Saturation | 0..254 | ×360/254 and ×100/254 | degrees / % |
| ColorControl colour temperature | mireds | 1e6 ÷ mireds, clamped 1000..12000 | K |
| TemperatureMeasurement / Thermostat | centi-°C | ÷100 | °C |
| RelativeHumidityMeasurement | centi-percent 0..10000 | ÷100 | % |
| IlluminanceMeasurement `MeasuredValue` | `10000·log10(lux)+1` | `10^((v−1)/10000)`, 1 d.p. | lux |
| WindowCovering lift `0x000E` / tilt `0x000F` `…Percent100ths` | 0..10000, 0 = fully open | ÷100 then inverted | % open (0 = closed, 100 = open) |
| ElectricalPowerMeasurement Voltage `0x0004` | mV | ÷1000 | V |
| ElectricalPowerMeasurement ActiveCurrent `0x0005` | mA | ÷1000 | A |
| ElectricalPowerMeasurement ActivePower `0x0008` | mW | ÷1000 | W |
| ElectricalEnergyMeasurement `0x0091` attr `0x0001` field `0` | mWh | ÷1 000 | Wh (Sensor and Outlet) |
| PowerSource `BatPercentRemaining` `0x000C` | half-percent, 0..200 | ÷2 | % |
| PowerSource `BatChargeLevel` `0x000E` | OK=0, Warning=1, Critical=2 | ≥1 | battery low |
| PressureMeasurement `MeasuredValue` | 0.1 kPa | none | hPa |
| FlowMeasurement `MeasuredValue` | 0.1 m³/h | ÷10 | m³/h |
| SoilMeasurement `SoilMoistureMeasuredValue` `0x0001` | % | none | % |
| Concentration `MeasuredValue 0x0000` | per `MeasurementUnit 0x0008` | unit-aware | ppm (CO2, CO) / µg/m³ (VOC, PM, formaldehyde, NO₂, ozone) / Bq/m³ (radon) |

`MeasurementUnitEnum`: `PPM=0, PPB=1, PPT=2, MGM3=3, UGM3=4, NGM3=5, PM3=6, BQM3=7`. Concentrations convert only within a kind. A ppm field accepts PPM, PPB and PPT, and a µg/m³ field accepts UGM3, MGM3 and NGM3. Any other reported unit leaves the field null. Radon accepts only `BQM3`. When `MeasurementUnit` is absent the value is taken as PPM for a ppm field, UGM3 for a µg/m³ field and BQM3 for radon. The AirQuality enum is surfaced only for ordinals 1–6 (0 publishes nothing), and only on the Sensor shape.

The concentration clusters share one two-attribute shape: CO `0x040C`, CO2 `0x040D`, NO₂ `0x0413`, ozone `0x0415`, PM2.5 `0x042A`, formaldehyde `0x042B`, PM1 `0x042C`, PM10 `0x042D`, TVOC `0x042E` and radon `0x042F`.

Window covering lift reads `CurrentPositionLiftPercent100ths` (`0x000E`), and falls back to whole-percent `CurrentPositionLiftPercentage` (`0x0008`) when only that is present. Tilt is `0x000F`, not `0x000E`, which is the lift attribute.

## Attributes, enums and commands

Before a command reaches the wire, each invoke is checked against the cluster's `AcceptedCommandList` (`0xFFF9`) and each
attribute write against its `AttributeList` (`0xFFFB`), as the device last reported them. A command the device does not
list is refused with the command or attribute named and none of its standard values is sent, so an OnOff with the OffOnly feature is turned
off but never sent `On`, and a setpoint the thermostat does not have is never written. A cluster whose lists were not read
is not checked. Values a vendor pack carries are sent before this check, so a command that mixes them with a standard
value the device does not list has its vendor values applied and its standard values refused.

### Thermostat `0x0201`

| Attribute | Id | Canonical |
|---|---|---|
| `LocalTemperature` | `0x0000` | current temperature |
| `OccupiedCoolingSetpoint` / `OccupiedHeatingSetpoint` | `0x0011` / `0x0012` | `climate.coolingSetpoint` / `climate.heatingSetpoint`, declared only when both are present |
| `SystemMode` | `0x001C` | `0` system_off, `1` auto, `3` cool, `4` heat, `7` fan_only, `8` dry |
| `ControlSequenceOfOperation` | `0x001B` | fallback for the supported modes |

`system_off` is always offered. The other modes come from the FeatureMap (bit 0 heat, bit 1 cool, bit 5 auto), plus `fan_only` when FanControl is on the endpoint. Without a FeatureMap, `ControlSequenceOfOperation` decides. When neither is readable, or no mode beyond `system_off` results, the whole canonical mode list is offered. `climate.targetTemperature` follows the FeatureMap; on a heat and cool device, SystemMode 3 or 6 writes the cooling setpoint.

`KeypadLockout` `0x0001` of `ThermostatUserInterfaceConfiguration` `0x0204` is `climate.childLock`, declared when the cluster lists it. Level 0 reads `unlocked` and any higher level reads `locked`. `locked` writes the level the device already holds, else 1, and `unlocked` writes 0.

A Thermostat serves further members; each is declared only when the device serves its attribute, feature or command, and is otherwise absent.

| Member | Source | Tokens |
|---|---|---|
| `climate.runningState` | `ThermostatRunningState` `0x0029`, a relay bitmap | `heat` for Heat (bit 0) or HeatStage2 (bit 3), `cool` for Cool (bit 1) or CoolStage2 (bit 4), `fan` for Fan (bit 2), FanStage2 (bit 5) or FanStage3 (bit 6), else `idle` |
| `climate.preset` | `PresetTypes` `0x0048`, `Presets` `0x0050` and `ActivePresetHandle` `0x004E`, with the Presets feature (FeatureMap bit 8) | see the table below |
| `climate.fanMode` | `FanMode` `0x0000` of FanControl `0x0202` on the same endpoint, offered by its `FanModeSequence` | `low`, `medium`, `high`, `auto` |

The running state is read in the order heat, cool, fan, idle, so a fan that runs while the unit heats reads `heat`. Spec bits that have no running-state token are not shown, and `drying`, `defrosting` and `preheating` are never produced.

The tokens offered are those of the scenarios the device lists in `PresetTypes`, which the device fixes, so editing the `Presets` list does not change them.

| `PresetScenarioEnum` | Token |
|---|---|
| Occupied `1` | `home` |
| Unoccupied `2` | `away` |
| Sleep `3` | `sleep` |
| Wake `4`, Vacation `5`, GoingToSleep `6`, UserDefined `254` | not offered |

`ActivePresetHandle` reads as the token of the scenario of the preset with that handle, and empty when no preset is active or its scenario has no token. Choosing a preset sends `SetActivePresetRequest 0x06` with the handle of the first preset of that scenario in the device's `Presets` list, and sends nothing when the list holds none; the preset is declared read-only when the cluster's AcceptedCommandList does not name the command. The tokens `comfort`, `eco`, `boost`, `manual` and `activity` have no Matter scenario and are never offered.

The fan mode sequences offer `low`, `medium`, `high` for `OffLowMedHigh`, `low`, `high` for `OffLowHigh`, `low`, `medium`, `high`, `auto` for `OffLowMedHighAuto`, `low`, `high`, `auto` for `OffLowHighAuto`, `high`, `auto` for `OffHighAuto` and `high` for `OffHigh`. `FanMode` reads `1` low, `2` medium, `3` high, `4` high, `5` auto, and Off (0) and Smart (6) read empty. A token the sequence does not offer is not sent. `climate.targetHumidity` is never filled, because Thermostat has no humidity setpoint.

### Door lock `0x0101`

`DoorState` `0x0003` reads `0` open, `1` closed, `5` ajar into the lock's door state. `locked` sends `LockDoor 0x00`. With the Unbolting feature (FeatureMap bit 12) `UnlockDoor` also pulls the latch, so `unlocked` sends `UnboltDoor 0x27` and `unlatched` sends `UnlockDoor 0x01`. Without it `unlocked` sends `UnlockDoor` and `unlatched` is neither offered nor sent. An unlock is refused and nothing is sent while the FeatureMap is unknown.

### Fan `0x0202`

Percent is read from `PercentCurrent` `0x0003`, else `PercentSetting` `0x0002`. `FanMode` reads `0` stopped, `1` low, `2` medium, `3` high, `4` high, `5` auto. `AirflowDirection` `0x000B` reads `0` forward, `1` reverse.

Rocking and wind are the same on a Fan and an Air purifier. `RockSupport` `0x0007` non-zero declares `oscillating`, which reads true while any supported bit of `RockSetting` `0x0008` is set; turning it on writes every supported bit and turning it off writes 0. `WindSupport` `0x0009` non-zero declares `presetMode` with `sleep_wind` (bit 0) and `natural_wind` (bit 1) for the bits it names. `WindSetting` `0x000A` reads as the one wind mode that is on, and empty when none or both are; choosing a mode writes its bit. A wind mode the device does not support is not sent, and there is no token to switch wind off.

### Air purifier

An endpoint with the AirPurifier device type `0x002D` is an Air purifier device. It holds the fan members of a Fan, the readings of a Sensor and the two filters, and declares a member only when its cluster, attribute or command is on the device.

An AirPurifier endpoint with neither OnOff nor Fan Control is refused: it is published as an Unknown device.

- `airpurifier.isOn` follows OnOff `0x0006` when the endpoint has it and writes On or Off. Without the OnOff cluster it reads true while FanMode is not 0 and writes FanMode On 4 / Off 0 like a Fan. `fanMode`, `percent` and `direction` read and write as on a Fan.
- The readings are the clusters and units a Sensor maps: temperature, humidity, CO₂, VOC, PM1, PM2.5, PM10 and formaldehyde. `airQualityIndex` stays empty.
- `airQuality` reads the AirQuality cluster `0x005B` ordinal 1–6 as `good`, `fair`, `moderate`, `poor`, `very_poor` or `extremely_poor`; Unknown (0) reads empty.
- `hepaFilterLife` and `carbonFilterLife` read `Condition` (percent); `hepaFilterChange` and `carbonFilterChange` read `ChangeIndication` as `ok`, `warning` or `critical`. The HEPA filter is cluster `0x0071` and the activated carbon filter `0x0072`.
- `airpurifier.command` offers `reset_hepa_filter` and `reset_carbon_filter` for each filter cluster whose AcceptedCommandList names `ResetCondition 0x00` (or that has no list), and sends `ResetCondition` to that cluster on the purifier's endpoint. A reset of a filter cluster the device does not have is refused and nothing is sent.

A purifier's separate sensor endpoints join it through the rule in "Measurement endpoints of one physical device": a reading that the purifier shows as a field it does not show yet moves onto it. A reading whose only form on a Sensor is an untyped property also moves onto a device that has a field for it, which is how the AirQuality cluster of a separate Air Quality Sensor endpoint reaches the purifier.

### Appliances

An endpoint with the LaundryWasher, LaundryDryer, Dishwasher or MicrowaveOven device type is an Appliance device whose `deviceClass` is `laundry_washer`, `laundry_dryer`, `dishwasher` or `microwave_oven`. A member is declared only when its cluster, attribute or command is on the device. An endpoint that serves none of them is published as an Unknown device. Refrigerator `0x0070`, Cooktop `0x0078` and Oven `0x007B` endpoints are Appliance devices as well, with `deviceClass` `refrigerator`, `cooktop` or `oven`; they publish when they serve On/Off.

| Member | Source | Notes |
|---|---|---|
| `appliance.operationalState` | OperationalState `0x0060` `OperationalState` `0x0004` | Stopped, Running, Paused and Error read as `stopped`, `running`, `paused` and `error`; any other state reads empty |
| `appliance.command` | OperationalState commands | `start` (Start `0x02`), `pause` (Pause `0x00`), `resume` (Resume `0x03`) and `stop` (Stop `0x01`), each offered only when the AcceptedCommandList names it, and sent to the endpoint's OperationalState cluster |
| `appliance.mode` | Mode cluster of the device type: LaundryWasherMode `0x0051` for a washer and a dryer, DishwasherMode `0x0059`, MicrowaveOvenMode `0x005E` | The device's own `SupportedModes` labels are the tokens; choosing one sends `ChangeToMode` with the mode number the device reports for it. Read-only when `ChangeToMode` is not accepted |
| `appliance.phase` | `PhaseList` `0x0000` entry at `CurrentPhase` `0x0001` | Declared when `PhaseList` is a list (a null list means no phases) and `CurrentPhase` is served; empty while `CurrentPhase` is null |
| `appliance.remainingTime` | `CountdownTime` `0x0002` | Seconds |
| `appliance.error` | `OperationalError` `0x0005` | `NoError` reads empty; the other base errors read `UnableToStartOrResume`, `UnableToCompleteOperation` and `CommandInvalidInState`; a manufacturer error (`0x80`–`0xBF`) reads its `ErrorStateLabel`; any other id reads empty |
| `appliance.isOn` | OnOff `0x0006` | Writes On or Off |

A command the device refuses in its response, or whose command or mode the lists do not name, is refused and the cause is reported.

### Appliance channels

A Refrigerator `0x0070` with Temperature Controlled Cabinet `0x0071` endpoints, a Cooktop `0x0078` with Cook Surface `0x0077` endpoints and an Oven `0x007B` with cabinet or cook surface endpoints are one Appliance device, with the host's source id and one channel per child, numbered by the child's endpoint id. A child is any endpoint beneath the host whose mapped clusters are all among the members below and that serves OnOff or TemperatureControl. A channel is named by the child's UserLabel or FixedLabel, then the label of a Descriptor `TagList` entry, then the semantic tags of the Refrigerator namespace (Refrigerator, Freezer) and the Common Position namespace (Left, Right, Top, Bottom, Middle, Row, Column) joined by a space, then `Endpoint {id}`. The device class is `refrigerator`, `cooktop` or `oven`. Each channel declares only the members its child serves:

| Member | Matter | Writable |
|---|---|---|
| `isOn` | OnOff `0x0006` `OnOff` | yes; a child without OnOff declares none. On is refused where the device's `AcceptedCommandList` names only Off, as a cook surface does |
| `currentTemperature` | TemperatureMeasurement `0x0402` `MeasuredValue`, hundredths of a degree | no |
| `targetTemperature` | TemperatureControl `0x0056` `TemperatureSetpoint`, with `MinTemperature`, `MaxTemperature` and `Step` as the range | yes, when the device accepts `SetTemperature` |
| `temperatureLevel` | TemperatureControl `SelectedTemperatureLevel`, an index into `SupportedTemperatureLevels`, whose strings are the allowed values | yes, when the device accepts `SetTemperature` |

A target must lie on the `Step` from the minimum. A target is sent as `SetTemperature` with `TargetTemperature` and a level as `SetTemperature` with `TargetTemperatureLevel`; both in one command are refused. A write to a channel that does not exist, to a member the channel does not declare or declares read-only, outside the range, or with a level the device does not list is refused and nothing is sent. A cabinet or cook surface that carries a typed feature a channel has no member for, or has no appliance above it, stays its own device as before. When a node first composes, the cabinet and cook surface endpoints that were devices are retired into the appliance; Reeve keeps their history, and references to them need repair. See [appliance channels](../architecture/plugin.md#appliance-channels) for the rule.

### Water heater

An endpoint with the WaterHeater device type `0x050F` is a Water heater device, even though it carries a Thermostat. An endpoint with neither OnOff nor a Thermostat `SystemMode` is published as an Unknown device.

- `waterheater.isOn` follows OnOff `0x0006` when the endpoint has it. Without the OnOff cluster it reads true while Thermostat `SystemMode` `0x001C` is Heat (4) and false otherwise, and writes Heat or Off (0).
- `currentTemperature` reads `LocalTemperature` `0x0000` and `targetTemperature` reads and writes `OccupiedHeatingSetpoint` `0x0012`, in hundredths of a degree. Each is declared only when the attribute is served. The target's range is `MinHeatSetpointLimit` to `MaxHeatSetpointLimit`, else `AbsMinHeatSetpointLimit` to `AbsMaxHeatSetpointLimit`, else open.
- `waterheater.mode` is the `SupportedModes` labels of WaterHeaterMode `0x009E`, with `CurrentMode` read back and `ChangeToMode` sent for a choice.
- `waterheater.boost` reads WaterHeaterManagement `0x0094` `BoostState` `0x0005` (Active is true). It and `waterheater.boostDuration` are declared only when the cluster serves `BoostState` and its `AcceptedCommandList` names `Boost` `0x00`. Turning boost on sends `Boost` with its `BoostInfo` (field 0) holding `Duration` (field 0 of that struct) from `waterheater.boostDuration`, a whole number of seconds from 1 to 4294967295, and turning it off sends `CancelBoost` `0x01`. Boost on without a duration, a duration without a boost, and a duration outside the range are refused and nothing is sent. The duration is not read back, because Matter does not store it, so `waterheater.boostDuration` always reads as unknown: the client sends it with every boost on.
- An away mode, the tank level, and the readings of ElectricalPowerMeasurement and ElectricalEnergyMeasurement are not shown.

### Valve `0x0081`

`CurrentState` `0x0004` gives `IsOpen`, true only for Open (1), so Transitioning (2) reads closed. `CurrentLevel` `0x0006` gives the position and is declared only when present. `valve.isOpen` sends `Open 0x00` or `Close 0x01`. `valve.position` 1–100 sends `Open` with `TargetLevel` (field 1), and 0 sends `Close`. `valve.state` is a command key: `opening` sends `Open` and `closing` sends `Close`, and no `stopped` is offered because Matter has no Stop. State never fills it.

### Speaker `0x0022`

A speaker is a media player with a volume and a mute, and no playback state. `OnOff` `0x0006` `OnOff` is the mute inverted: on means sound, off means muted, so `IsMuted` is true when it reads false. `LevelControl` `0x0008` `CurrentLevel` `0x0000` is the volume on the same 0–254 to 0–100 percent scale as a light's brightness. Each slot is declared only when its cluster is present, both are controllable, and every other media player slot stays empty.

`mediaplayer.isMuted` true sends `Off 0x00` and false sends `On 0x01`, both with an empty payload. `mediaplayer.volume` sends `MoveToLevel 0x00` with `Level`, `TransitionTime` 0 and ExecuteIfOff in both option fields, so the volume changes while muted, never `MoveToLevelWithOnOff 0x04`, which would unmute. A nonzero volume sends at least level 1, and the level is kept within `MinLevel` `0x0002` and `MaxLevel` `0x0003` when the device reports them. Volume 0 sends `MoveToLevel` with `MinLevel`, or level 1 when the device does not report it; it never sends `Off`, because muting is the separate toggle.

### Video player `0x0023`, `0x0028`

A Casting Video Player or Basic Video Player is a media player. `OnOff` `0x0006` is its power, `mediaplayer.isOn` (written as On/Off), not a mute. `LevelControl` `0x0008` gives the volume as for a speaker. MediaPlayback `0x0506` gives `CurrentState` `0x0000` (Playing, Paused, NotPlaying as idle, Buffering), `Duration` `0x0002` and `SampledPosition` `0x0003` in seconds, each declared only when the attribute is served. `mediaplayer.command` offers the verbs whose command the device lists: `play` `0x00`, `pause` `0x01`, `stop` `0x02`, `previous` `0x04` and `next` `0x05`, sent with an empty payload; a verb the device does not list is refused before the wire. Source, title, artist and sound mode are not mapped, and the off, standby and on states are not reported because Matter has none. A video player with neither OnOff nor MediaPlayback is an Unknown device.

### EV charger

An endpoint with the EVSE device type `0x050C` is an EV charger. Each member is declared only when the attribute is served.

| Member | Source |
|---|---|
| `evcharger.state` | EnergyEvse `0x0099` `State` `0x0000`, as the tokens of the SDK in the order of the spec |
| `evcharger.chargingEnabled` | `SupplyState` `0x0001`: ChargingEnabled and Enabled are true; Disabled, DisabledError and DisabledDiagnostics are false; DischargingEnabled is not reported. Controllable only when the device lists `Disable` `0x01` and `EnableCharging` `0x02` |
| `evcharger.maximumChargeCurrent` | `UserMaximumChargeCurrent` `0x0009`, milliamperes as amperes, written as an attribute; the range is `MinimumChargeCurrent` `0x0006` to `CircuitCapacity` `0x0005` |
| `evcharger.circuitCapacity` | `CircuitCapacity`, amperes |
| `evcharger.sessionEnergy`, `evcharger.sessionDuration` | `SessionEnergyCharged` `0x0042` in watt-hours, `SessionDuration` `0x0041` in seconds |
| `evcharger.mode` | the `SupportedModes` labels of EnergyEvseMode `0x009D`, `ChangeToMode` for a choice |
| `evcharger.fault` | `FaultState` `0x0002` by the name the spec gives, nothing for NoError |
| `evcharger.stateOfCharge` | `StateOfCharge` `0x0030`, percent |
| `evcharger.power`, `evcharger.energy` | ElectricalPowerMeasurement `ActivePower` and ElectricalEnergyMeasurement `CumulativeEnergyImported` on the same endpoint, or on an Electrical Sensor endpoint that joins by the measurement composition |

`evcharger.chargingEnabled` true sends `EnableCharging` with `ChargingEnabledUntil` null, `MinimumChargeCurrent` and `MaximumChargeCurrent` set to the charger's `MinimumChargeCurrent` and `CircuitCapacity`, and false sends `Disable`. Enabling without those two attributes served, a current outside the range, and a command the device does not list are refused and nothing is sent. Discharging, targets and diagnostics are not mapped.

### Window covering `0x0102`

`Type` `0x0000` selects the cover class: `0`–`3`, `5`, `6` shade, `4` curtain, `7`, `8` blind. Commands are `UpOrOpen 0x00`, `DownOrClose 0x01`, `StopMotion 0x02`, `GoToLiftPercentage 0x05` and `GoToTiltPercentage 0x08`. A canonical position of 100 sends lift percentage 0 (open).

### Closure `0x0104` and Closure Dimension `0x0105`

A Closure endpoint (`0x0230`, Closure Control) and each Closure Panel endpoint (`0x0231`, Closure Dimension) is its own Cover. Panels are not folded into their parent: each panel has its own `SetTarget`, and one Cover position cannot stand for several panels, while the closure's own `MoveTo` drives the whole assembly. Closure Dimension carries no tilt, so `cover.tiltPercent` and `cover.deviceClass` are never declared for either; a panel that translates or rotates is shown by its position like any other, while a panel with the Modulation feature is not (see below). An endpoint with either cluster and no device type is also a Cover. Discovery, state and commands all call one function, `CoverFlavourOf`, over the clusters the endpoint's accumulated state holds. The order is fixed: Closure Control makes a Closure, else Closure Dimension a Closure Panel, else a window covering; an endpoint with both closure clusters is a Closure. Choosing the flavour never reads a cluster, so a window-covering command reads nothing for it. The flavour follows the accumulated state, and discovery declares the device once. An endpoint whose first known device type is Closure or Closure Panel is never a window covering, because those device types forbid Window Covering `0x0102`; an endpoint that lists Window Covering `0x0202` before a closure type is classified by the Window Covering type. If its Closure Control or Closure Dimension cluster was not read, discovery declares it an unknown device with no controls, state publishes no typed Cover state (the raw cluster snapshot is published as for any unknown device), and every cover command is refused with a message that the cluster was not read and nothing was sent. Discovery, state and commands take the device type from the same value, the first known entry of the endpoint's device type list. If the cluster later arrives through the wildcard subscription or the state poll, state and commands treat the endpoint as a Closure or Closure Panel while the host still holds the unknown device until the next rediscovery; a rediscovery declares the Cover only if the endpoint's ServerList advertises the cluster. An endpoint with no closure device type and no closure cluster is a window covering as before.

Closure Control reports its position as a discrete value. Closure Dimension reports `CurrentState.Position` in percent100ths, and the specification says only that in most products `0.00%` is fully open and `100.00%` fully closed, naming panels with the Modulation feature as a case where it is not: with ModulationType SlatsOrientation or StripesAlignment the panel is closed at both `0.00%` and `100.00%` and open at `50.00%`, and the other modulation types describe a flow level (slat openwork, opacity, ventilation) rather than an open and a closed end. The plugin therefore maps a panel's position only when it has the Positioning feature and not the Modulation feature, inverts it as it does for window coverings (`0.00%` is open, the opposite of `cover.position`), and uses one predicate, `ClosurePanelPositionIsConvertible`, in discovery, state and commands. A panel with the Modulation feature declares no `cover.state`, a read-only position that is never published, and refuses `open`, `close` and a position before the wire with a message naming the Modulation feature; Reeve does not convert such a position.

| | Closure Control (Closure) | Closure Dimension (Closure Panel) |
|---|---|---|
| `cover.position` | read-only: `OverallCurrentState.Position` FullyClosed 0, FullyOpened 100, every other value (PartiallyOpened, Pedestrian, Ventilation, Signature) null | read and write: `CurrentState.Position` percent100ths inverted; a write sends `SetTarget 0x00` with `Position` |
| `cover.state` | `open` sends `MoveTo 0x01` with `Position` MoveToFullyOpen 1, `close` MoveToFullyClosed 0, `stop` sends `Stop 0x00` | `open` sends `SetTarget` position 0, `close` position 10000; no `stop`, the cluster has none |
| `cover.moving` | `MainState` Moving | not declared |
| Features read | Positioning declares `cover.state` and publishes the position; Instantaneous removes `stop` and `cover.moving` | Positioning and not Modulation declare the position and `cover.state` |

`MoveTo` and `SetTarget` are timed commands and are sent with a 10 s timed-invoke window, as are the commands of DoorLock and EnergyEvse. Without the Positioning feature the endpoint is a Cover with no `cover.state` and no position, and an `open`, `close` or position command is refused; a numeric position sent to a Closure is refused, since it has only the discrete ones. A command the device's `AcceptedCommandList` does not name, such as `Stop` on an Instantaneous closure, is refused before the wire. While the current state's `Latch` is true (`OverallCurrentState.Latch`, `CurrentState.Latch`), the device answers a position change with `INVALID_IN_STATE` unless the command also sets `Latch` false. Reeve never unlatches a closure on its own, because that is a security decision. The latch is checked on the state the command is translated against, after any fresh read of the cluster, so a latch that changed since the last report is read before the decision: `open`, `close` and a position are refused before the wire with a message that tells the operator to unlatch the closure on the device first. `stop` is still sent. A latch the device reports as unknown does not refuse the command. The latch control, speed, calibration, ventilation and pedestrian positions, protection and manual-operation features are not mapped.

### Light

Writes become `On 0x01` / `Off 0x00`, `MoveToLevelWithOnOff 0x04`, `MoveToColorTemperature 0x0A`, `MoveToHueAndSaturation 0x06` and `MoveToColor 0x07`. A light with white only (a FeatureMap with CT and neither HS nor XY, or a ColorTemperatureLight `0x010C`) refuses a colour and nothing is sent. A colour goes out in a model the light's ColorControl FeatureMap offers: a light with XY and no HS takes a hue and saturation colour converted to `MoveToColor`, and a light with HS and no XY takes an RGB or XY colour converted to `MoveToHueAndSaturation`. A light that offers both, or whose FeatureMap is not known, takes `MoveToHueAndSaturation` for a hue and saturation colour and `MoveToColor` for any other. Brightness 0 sends `Off`; any other percent sends at least level 1. `CurrentX` / `CurrentY` (`0x0003` / `0x0004`) are divided by 65535.

### Battery

PowerSource fills the battery level on Sensor, Climate, SmokeCoAlarm, Lock, Vacuum and scene-controller devices. Cover, Fan and Valve publish battery low only, and Camera publishes neither. Light, Switch, Outlet and Speaker have no battery slot, so they carry `matter_battery_percent` and `matter_battery_low` as unmapped properties.

### Camera

An endpoint resolves to Camera by device type or by `CameraAvStreamManagement` `0x0551`. Four clusters are mapped.

| Cluster | Attributes (decimal ids) | Canonical |
|---|---|---|
| CameraAvStreamManagement `0x0551` | `TwoWayTalkSupport` 9, `CurrentFrameRate` 12, `HDRModeEnabled` 13, `SoftRecordingPrivacyModeEnabled` 19, `SoftLivestreamPrivacyModeEnabled` 20, `HardPrivacyModeOn` 21, `NightVision` 22, `NightVisionIllum` 23, `LocalVideoRecordingEnabled` 37, `LocalSnapshotRecordingEnabled` 38, `StatusLightEnabled` 39, `ImageRotation` 34, `ImageFlipHorizontal` 35, `ImageFlipVertical` 36 | privacy shutter, livestream and recording privacy, night vision and its illumination, frame rate, HDR, two-way talk, recording, snapshot recording, status light, image orientation |
| CameraAvStreamManagement `0x0551` audio | speaker `SpeakerMuted` 25, level 26, max 27, min 28; microphone `MicrophoneMuted` 29, level 30, max 31, min 32, `MicrophoneAGCEnabled` 33 | mute, volume percent, AGC |
| CameraAvSettingsUserLevelManagement `0x0552` | `MPTZPosition` 0 (pan 0, tilt 1, zoom 2), `MPTZPresets` 2, `ZoomMax` 4, `TiltMin`/`TiltMax` 5/6, `PanMin`/`PanMax` 7/8, `MovementState` 9 | pan, tilt, zoom, moving, preset |
| ZoneManagement `0x0550` | `Sensitivity` 5, `SensitivityMax` 4 | `camera.motionSensitivity` |
| Chime `0x0556` | `InstalledSounds` 0, `SelectedChime` 1, `Enabled` 2 | chime sound, chime enabled |

OccupancySensing bit 0 on a camera endpoint reads as `camera.motion`. An OnOff on the camera endpoint, or on an endpoint that joins the camera (see [camera members](../architecture/plugin.md#camera-members)), is `camera.light`, and a LevelControl beside it is `camera.lightBrightness`: `CurrentLevel` 0 to 254 as 0 to 100 percent, with `MinLevel` and `MaxLevel` as the range, declared only when the light serves a level. Both are written like a light's: a brightness outside the range or a command the device does not list is refused and nothing is sent, and a light with ColorControl stays a Light device. A Switch cluster on the camera endpoint or on a joined endpoint, such as a Doorbell `0x0148` or a Generic Switch under a Video Doorbell `0x0143` or Audio Doorbell `0x0141` (or under any other camera), makes the camera declare `camera.doorbellPressed` in its event types, and the first event of a press (`InitialPress`, which every momentary switch emits) raises it on the camera once per press; the events that follow it, whatever the switch's features, raise nothing. A Doorbell with no camera above it stays a button. Volume percent is `(level − min) / (max − min) × 100`. Zoom percent is `(step − 1) / (ZoomMax − 1) × 100`. `NightVision` reads `0` off, `1` on, `2` auto. `TwoWayTalkSupport` reads `0` none, `1` half_duplex, `2` full_duplex. Pan, tilt and zoom are commanded with `MPTZSetPosition` (zoom is field 2) and presets with `MPTZMoveToPreset`.

### Chime `0x0556`

An endpoint resolves to Chime by the Chime device type `0x0146` or, without a camera cluster, by the Chime cluster.

| Canonical | Matter |
|---|---|
| `chime.command` `play` | invokes `PlayChimeSound` `0x00` with no fields, so the chime plays its `SelectedChime` |
| `chime.sound` | the name of the `InstalledChimeSounds` 0 entry whose id is `SelectedChime` 1; writing a name writes that entry's id to `SelectedChime`; a name the chime has not installed refuses the whole command, so nothing is sent |
| `chime.enabled` | `Enabled` 2, read and written |

## Bridged device names

A device behind an Aggregator is named from its own BridgedDeviceBasicInformation: `NodeLabel` `0x0005`, else `ProductName` `0x0003`, else the node's name. The cluster numbers its attributes like BasicInformation, so `0x0001` is `VendorName`, which a bridge reports identically for every device it exposes and which is never used as a name. Only `NodeLabel`, `ProductName` and `Reachable` are read from a bridged device. Its vendor, serial number and unique id are ignored: bridged devices are keyed by node and endpoint, and identity comes from the root node. A bridged device whose endpoint number changes is a new device.

The walk records the name in the endpoint's stored interview, and a path with no read of its own (a reconnect re-publishing from the stored interview, or a re-walk whose read timed out) publishes the recorded one. A bridged endpoint with no recorded name makes a reconnect walk the node again so the name is read. The backend takes the name when it first creates the device and never overwrites it, so a user's rename in Reeve sticks, and so does the device's first name.

## Contact, leak, freeze and rain

BooleanState backs contact, leak, water freeze and rain sensors, so it is routed by the endpoint's device type, and the polarity differs:

| Device type | Canonical field | Polarity |
|---|---|---|
| Contact `0x0015` | `ContactOpen` | inverted: `!StateValue` |
| WaterLeakDetector `0x0043` | `LeakDetected` | pass-through: `StateValue` |
| WaterFreezeDetector `0x0041` | `FreezeDetected` | pass-through: `StateValue` |
| RainSensor `0x0044` | `RainDetected` | pass-through: `StateValue` |
| anything else or unknown | | not mapped, carried as the `matter_boolean_state` named property |

Discovery reads the device type from the node, and the state path cannot see the node, so the plugin caches it per source id at discovery time. A missing entry degrades to the raw property. When BooleanState is the only cluster an endpoint exposes there is no shape to carry the property, so discovery reports an unknown device holding that one property.

## Multi-endpoint nodes

On a multi-endpoint node the application clusters live on endpoint 1 and up, and endpoint 0 is the root and utility endpoint. A battery-powered thermostat typically reports `PowerSource` on endpoint 0 and the thermostat on endpoint 1, so the plugin reads endpoint 0's `PowerSource` during discovery and associates it with the application endpoint's device. Later endpoint 0 `PowerSource` reports are redirected the same way. A node whose endpoint 0 is permanently unreadable is bounded by a retry cap rather than blocking discovery.

### Outlet

An endpoint with the OnOffPlugInUnit or DimmablePlugInUnit device type is an Outlet device with one channel, numbered 1. A DimmablePlugInUnit whose endpoint serves LevelControl gives the channel a `brightness` member: `CurrentLevel` as a percentage like a light (0 to 254 is 0 to 100), with `MinLevel` and `MaxLevel` as the member's range. Writing `outlet.channels[n].brightness` sets the level; 0 switches the plug off, and a value above 100, below 0 or outside the range the device serves is refused. A plug of another type, or without LevelControl, has no brightness member and refuses a write to it.

Power comes from ElectricalPowerMeasurement on the same endpoint when the cluster is served. Voltage and current are declared only when the cluster serves `Voltage` and `ActiveCurrent`; the Sensor mapping follows the same rule. Energy comes from ElectricalEnergyMeasurement on the same endpoint and only when `CumulativeEnergyImported` is served. A plug that serves neither has no power members. A separate Electrical Sensor endpoint (`0x0510`) of the same node joins the Outlet by the rule in "Measurement endpoints of one physical device", so its readings show on the plug and its own device is retired.

### Switch channels

A power strip or multi-gang switch is one device, not one per endpoint. When a walk finds two or more on/off endpoints that map to the same type on a node with no Aggregator and no bridged endpoint, they are published as one device: an Outlet when any of the endpoints is a plug (the plug and plug-in-unit types), otherwise a Switch (Pump, MountedOnOffControl, MountedDimmableLoadControl, and an OnOff-only endpoint of no declared type).

The source id is `{nodeId}:{lowest endpoint}`. Each endpoint is a channel numbered by its endpoint id (`switch.channels[5].isOn` or `outlet.channels[5].isOn` is endpoint 5), with the channel id `ep{endpoint}`. A channel is named by its endpoint's `UserLabel` (`0x0041`), else its `FixedLabel` (`0x0040`), else `Endpoint {n}`; duplicate names get the endpoint id appended. Only the lowest endpoint's extra properties (battery, unmapped properties, vendor-pack fields) reach the strip. On an Outlet strip the plugin publishes the power, voltage, current and energy of each endpoint on its channel, but the strip declares no power members of its own, so Reeve shows the readings of the first metered channel as the strip's power. A Sensor endpoint of the node does not join a strip. Lights and the endpoints of a bridge stay one device per endpoint.

The published state is every channel's last known value, held until every channel has a value. A command to the strip's own source is routed by channel number to the endpoint; a command naming a channel the strip does not have, or carrying anything but a channel on/off, is refused and nothing is sent. Reeve's Rediscover device action (the host route `POST api/devices/sources/{sourceId}/rediscover`, where `{sourceId}` is the device source's id in Reeve) re-interviews the node without publishing; a node whose session another replica holds answers `NotOwner`.

The strip is formed or dissolved only by a walk that read the PartsList and gave every listed endpoint a verdict (its Descriptor answered and, if it advertises OnOff, OnOff was read). Any other walk keeps the last model.

### Rotary remotes

A scroll wheel on a remote is one `Dial n` channel of the scene controller, not three buttons. The wheel's two rotation endpoints and its push endpoint are recognised by their Descriptor `TagList` (see [dials](../architecture/plugin.md#dials)).

| Switch event of a rotation endpoint | Reeve event on the dial's channel |
|---|---|
| first `InitialPress` of a sequence | `dial.rotated`, `Steps` 1 clockwise or -1 counter-clockwise |
| `MultiPressOngoing`, `MultiPressComplete` | `dial.rotated` with the steps not reported yet, or nothing when there are none |
| `InitialPress` after a later press was released without a `MultiPressOngoing` | `dial.rotated` with 1 step: a new sequence began and the end of the last one was lost |
| `MultiPressComplete` with 1 after such a release | `dial.rotated` with 1 step |
| `ShortRelease` and every other event | nothing |

A remote with dials has a read-only `lastUsedDial` value: 1 for its first dial in the channel list, changing when another dial is turned or pressed. It is the dial last used, not one selected on the remote.

The push endpoint raises the same button events as any button, on the dial's channel. For a button, `MultiPressComplete` with a count of 1, 2 or 3 raises `button.singleClick`, `button.doubleClick` or `button.tripleClick`; any other count raises nothing.

### Measurement endpoints of one physical device

One physical device is one Reeve device wherever Reeve's device types can hold it. The group of a node without a bridge is all its application endpoints. Behind a bridge, each Bridged Node endpoint together with the endpoints its own `PartsList` names is one group, and an endpoint that two bridged nodes both name belongs to none. Endpoints of different groups never merge.

An endpoint whose own mapping is a Sensor and which carries no manufacturer cluster is a measurement endpoint. Its readings are placed one by one, in ascending endpoint order. A reading goes to the first device of the group, other than a Sensor, that shows the reading as a typed field it does not show yet and whose meaning does not depend on the endpoint that hosts it: the reading maps to the same field alone, with its own device types and with none. A reading that a Sensor can show only as an untyped property goes to such a device when that device has a typed field for it. Every other reading goes to the group's Sensor device, which shows each endpoint's reading as that endpoint's own device type maps it, so no reading is lost and a leak, contact, freeze or rain alarm stays that alarm. A reading whose field is already on that Sensor device starts the next Sensor device, which is anchored at the endpoint that brought it.

A thermostat with a separate endpoint of temperature and humidity is therefore one Climate device with `climate.currentHumidity` (the thermostat keeps its own `LocalTemperature`) and one Sensor device with the temperature. Two temperature probes are two Sensor devices; the second one holds only the temperature, and the other readings of its endpoint sit on the first. A water leak detector with a humidity reading next to a temperature probe is one Sensor device with the temperature, the humidity and the leak alarm. An endpoint with a manufacturer cluster, or with any cluster that makes it more than a measurement, is published per endpoint.

An endpoint keeps its own source and device as long as one of its readings stays on it. An endpoint whose readings all went to other devices is retired: its source is named in the replacements of the devices that took its readings, and Reeve retires its old device. The old device keeps its name and history, but its room does not move, and scenes, automations and other references to it are marked for repair (`device.replaced`) instead of being carried over. A retired endpoint's battery goes to the first device that can show it. An endpoint that later stops fitting comes back as its own device. As with switch channels, only a group whose every endpoint got a verdict is composed again, and only when every Descriptor that defines groups answered; any other walk keeps the last composition.

### Walking the PartsList

Discovery reads every endpoint the root `PartsList` names, one after another. A ceiling of 1024 endpoints per node bounds the walk: entries past it get no device, the walk raises the `matter_parts_list_past_walk_ceiling` issue and the Endpoints view says how many were left out. An endpoint whose Descriptor does not answer is probed blind, cluster by cluster, each read up to 15 s; after two slow, empty endpoints in a row the rest wait for the next walk. An endpoint without a reading keeps its last device, interview and view entry, and one never read shows as `not-read`.

### The Endpoints view

The Endpoints view lists, per node, every endpoint with its device types, outcome and a cluster table (`Cluster`, `Name`, `Class`, `Owner`). Endpoint 0 has the outcome `root`, and an endpoint whose Descriptor does not answer is `unreadable`. For each cluster that holds values the generated model table names, the view prints the attributes with raw and readable values: an enum reads as its value name, a bitmap as its set bits, a null as `unknown`, and a list shows at most 10 entries. Octet strings, records, fabric-sensitive attributes, `AccessControl` and `GroupKeyManagement` are not shown, and a cluster with hidden attributes says how many. Values come from this replica's accumulator without a live read; a replica that cannot hold values says `Values are shown by the owner replica.` The page lists at most 3000 value rows.

## SmokeCoAlarm `0x005C`

Decimal attribute keys: `ExpressedState 0`, `SmokeState 1`, `COState 2`, `BatteryAlert 3`, `DeviceMuted 4`, `TestInProgress 5`, `HardwareFaultAlert 6`, `EndOfServiceAlert 7`, `SmokeSensitivityLevel 11`, `FeatureMap 65532`.

- `AlarmStateEnum` is `Normal=0, Warning=1, Critical=2`. Any non-zero value means detected, because an alarm that only fires at Critical silently misses the warning level. The reported alarm state is the higher severity of the states present, and null (not "normal") when neither attribute is present.
- `EndOfLife = (EndOfServiceAlert == 1)`. `BatteryLow` comes from PowerSource `BatChargeLevel` when present and falls back to `BatteryAlert != 0`. `BatteryAlert` is an enum, so it never yields a battery level.
- A combined smoke and CO node maps to one device with both slots filled. Capability comes from the FeatureMap (bit 0 smoke, bit 1 CO) with attribute presence as the fallback. A smoke-only node leaves the CO fields null, not `false`.
- `SmokeSensitivityLevel` maps `0` to high, `1` to standard and `2` to low. This is the cluster's `SensitivityEnum` order (High 0, Standard 1, Low 2).
- The SmokeCoAlarm cluster carries no CO concentration attribute. `CoPpm` is filled from CarbonMonoxideConcentrationMeasurement `0x040C` on the same endpoint and is null without it.

## Robotic vacuum `0x0074`

The device type classifies a robot. When it was not read, the ladder's `RvcRunMode` row does, since no other class carries that cluster.

| Cluster | Id | Attribute | Canonical |
|---|---|---|---|
| RvcRunMode | `0x0054` | `SupportedModes` `0x0000`, `CurrentMode` `0x0001` | `vacuum.command` (start/stop), activity fallback |
| RvcOperationalState | `0x0061` | `OperationalState` `0x0004` | `vacuum.activity`, `vacuum.command` (pause/return_to_base) |
| RvcCleanMode | `0x0055` | `SupportedModes` `0x0000`, `CurrentMode` `0x0001` | `vacuum.fanSpeed` |
| Identify | `0x0003` | — | `vacuum.command` (locate) |
| PowerSource | `0x002F` | `BatPercentRemaining` `0x000C` | `vacuum.batteryLevel` (half-percents ÷ 2) |

Mode ordinals are vendor-assigned and never assumed. A run mode is found by its `ModeTags` (`Idle 0x4000`, `Cleaning 0x4001`), ignoring tags that carry a manufacturer code, and a clean mode by its `Label`. A robot offering no Cleaning-tagged mode gets no `ChangeToMode` for `start`, and one with no Idle-tagged mode gets none for `stop`.

### Activity

`OperationalState` is what the machine is doing and wins whenever it is present. `RvcRunMode` is the job selected and stands in only until the state arrives, because the two clusters are subscribed independently and the first push can carry one without the other.

| `OperationalState` | Canonical |
|---|---|
| `0x00` Stopped | `idle` |
| `0x01` Running | `cleaning` |
| `0x02` Paused | `paused` |
| `0x03` Error | `error` |
| `0x40` | `returning` |
| `0x41`, `0x42` | `docked` |
| `0x43`, `0x44`, `0x45` | `docked` |
| `0x46` | `idle` |

An ordinal outside the table yields null. The run mode serves as the fallback for an absent state: a mode tagged Cleaning reads `cleaning`, one tagged Idle reads `idle`, and any other reads null.

### Commands

Every canonical vacuum value reaches the wire as a cluster command, so the translator emits `ClusterInvoke` and not `ClusterWrite`, and the send path counts both as reaching the wire (`ReachesTheWire`). `start` on a paused robot issues `RvcOperationalState.Resume 0x03` instead of `ChangeToMode`.

| Verb | Cluster | Command |
|---|---|---|
| `start` | RvcRunMode, or RvcOperationalState when paused | `ChangeToMode 0x00` → Cleaning-tagged mode, or `Resume 0x03` |
| `stop` | RvcRunMode | `ChangeToMode 0x00` → Idle-tagged mode |
| `pause` | RvcOperationalState | `Pause 0x00` |
| `return_to_base` | RvcOperationalState | `GoHome 0x80` |
| `locate` | Identify | `Identify 0x00`, 15 s |
| `vacuum.selectedAreas` | ServiceArea | `SelectAreas 0x00` → the chosen rooms' `AreaId`s |

A verb is advertised only when the cluster carrying it is present, so a node without `RvcOperationalState` never offers `pause`. `locate` is always advertised for a vacuum.

Every verb's answer is read, because a refusal rides a delivered, successful invoke and the transport check sees nothing wrong:

| Cluster | Response | Status at |
|---|---|---|
| RvcRunMode, RvcCleanMode | the mode-change response | field 0, `StatusText` at 1 |
| RvcOperationalState | the operational-command response | field 0 is a struct whose field 0 is the error id; its label is at field 1, else field 2 |
| ServiceArea | the select-areas response | field 0, `StatusText` at 1 |

The operational response nests a struct where the other two carry the status flat.

What the job is goes out before the order to do it: `SelectAreas`, then `RvcCleanMode`, then the verbs, whatever order the caller composed the values in. A verb that leaves the robot mid-run (`pause`, `return_to_base`, or a `start` that resolves to `Resume`) goes out alone, and beside one of them every setting is withheld. `stop` ends the run, so settings beside it are accepted and sent after the halt. A robot can refuse a room or clean-mode change while it runs (`InvalidInMode`; `CleaningInProgress` is mapped too), and a refusal aborts the invokes queued behind it.

An empty room selection is never carried beside any verb. The picker has no clear gesture, so an empty set arriving beside a verb is the UI echoing back what the robot reported, and an empty `NewAreas` clears the selection, which robots read as the whole home. The read-back after a command always runs, because a refused verb leaves earlier invokes applied and the tile would otherwise show the old selection. Withheld settings carry a reason: `RefusedMidRun` (the device would refuse them in the state the verb leaves it in, warn, and the resident sets them again after the run) or `NothingSelected` (an empty picker echo, nothing refused and nothing to redo).

### ServiceArea `0x0150` rooms

The wire addresses a room by `AreaId` (uint32) and a resident addresses it by name. `MatterServiceAreas` reads `SupportedAreas 0x0000` into the map between the two.

| `AreaStruct` | Field | Read as |
|---|---|---|
| `AreaId` | 0 | the id every command carries |
| `AreaInfo.LocationInfo.LocationName` | 2 → 0 → 0 | the token, when present |

- An area need not have a name. `LocationInfo` is nullable, and a nameless area is still a room the robot cleans, so it becomes `Area <AreaId>`.
- A name need not be unique. Two rooms may both be named the same, and both are then suffixed with their `AreaId`. The suffix is the `AreaId` and not a positional index, so deleting one of two same-named rooms never re-points a stored token at the other. Suffixing is bounded, since a resident can name a room `Bedroom (4)`, and whatever is still ambiguous falls back to `Area <AreaId>`.
- Two `AreaStruct`s under one `AreaId` are one addressable area and keep one token, first name wins. A control character in a room name becomes a space.
- The name-to-id map is derived from the snapshot at send time and never cached, so a room renamed in the robot's own app cannot send a command to a different room.

| Attribute | Id | Canonical | Absent reads as |
|---|---|---|---|
| `SupportedAreas` | `0x0000` | the offered token list | no areas |
| `SelectedAreas` | `0x0002` | `vacuum.selectedAreas` | `null` |
| `CurrentArea` | `0x0003` | `vacuum.currentArea` | `null` |

| Direction | Reaches the wire as |
|---|---|
| discovery | a `selected_areas` token-set feature and a read-only `current_area` enum feature |
| command | `SelectAreas 0x00` on `0x0150`, `{"0":[<AreaId>,…]}` |

A robot that names no areas is offered no picker, because an allow-list of nothing is a control on which every choice is invalid.

The empty set is not an absence. `SelectedAreas: []` means the robot cleans the whole home, while an absent attribute means it has never said. An absent attribute reads `null` and a reported `[]` reads empty. A `SelectedAreas` entry that is not a parseable `uint32` makes the whole attribute unreadable rather than shortening the list, and so does a selection naming only rooms the device no longer lists. In both of those cases the model receives `null`, which means "not reported". A non-empty selection is otherwise filtered to the rooms the device still lists but never filtered down to nothing, because that would manufacture "whole home" from a stale read. `CurrentArea` drops an entry outside the allowed values the same way.

The command direction is whole or nothing. A request naming even one room the device no longer offers is refused whole, because narrowing it would clean fewer rooms than asked while reporting success. The report direction filters instead of refusing, because narrowing a report changes only what the resident is told, and blanking it would make the picker echo back a set missing every room.

`SelectAreas` answers with a response carrying Status at field 0 and StatusText at field 1. A robot that rejects the rooms (`UnsupportedArea`, `InvalidInMode`, `InvalidSet`) still returns a delivered command, so the plugin reads the response payload. An unreadable response is taken as acceptance.

`AllowedValues` is published by discovery, so the descriptor is re-published whenever the observed room set differs from what was last published for that source. The comparison is order-insensitive, since Matter guarantees no list order. The state path only revises a descriptor that discovery already sent, so it never creates a device from a poll. After a plugin restart the record of what was last published is empty, so a room renamed during the downtime stays stale until a discovery emit runs for that node. The picker is built from `ServiceArea` alone, with no `RvcRunMode` requirement.

### Commands on a replica that saw no report

Attribute reports reach only the replica that holds the adapter session, but a command can be handled by any replica. Every vacuum control is translated against accumulated state: the verb reads RvcRunMode and RvcOperationalState, the fan speed reads RvcCleanMode, and rooms read ServiceArea. The replication described in [the plugin page](../architecture/plugin.md#replicas) keeps every replica's accumulator current. When a replica cannot vouch for its view, the send path works out which clusters the translation consults and reads them from the device, in at most three rounds.

The same key consults different clusters depending on the verb: `start` resolves a run-mode ordinal and the operational state that separates it from `resume`, `stop` resolves only the ordinal, and `pause`, `return_to_base` and `locate` read nothing. On a replica that is not the session owner, clusters already present are re-read too, and the result is an overlay that is never seeded into the accumulator. A request naming rooms is refused if `SupportedAreas` is absent after the read.

## Not mapped

- `AirQualityIndex`. Matter's AirQuality cluster (`0x005B`) is a categorical enum (ordinals 1–6), and the canonical slot is a 0 to 500 US-AQI numeric scale that other producers fill. On a Sensor the enum is surfaced as the raw property `matter_air_quality_enum` instead; an Air purifier has the typed `airQuality` for it.
- `Noise`, `UvIndex`, `PresenceDetected`, `VibrationDetected` and `TamperDetected`. No cluster in the mapping table feeds them, so they stay unfilled.
- Valve `state` as a reading. `valve.state` is a command in the catalog, and Matter's `Transitioning` does not say whether the valve is opening or closing, so no motion is reported. `IsOpen` is derived directly.
- Thermostat `Occupancy` `0x0002`. Climate has no occupancy member, and the Sensor device that would carry it would need the source id of the thermostat endpoint, which the Climate device already has. The reading is not shown on any device.
- Fan `SpeedSetting` and the `Step` command.
