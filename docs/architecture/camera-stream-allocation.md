# Allocating streams on a Matter camera

A Matter camera will not open a WebRTC session that names no video stream. A viewer opening a camera that holds none allocates one first. Every field of `VideoStreamAllocate` (cluster `0x0551`, command `0x03`) has to fall inside limits only the camera knows, and a device that refuses answers with a bare `DYNAMIC_CONSTRAINT_ERROR` that names no field. So each value is derived from an attribute the camera itself published.

## Where each field comes from

The request is built in `MatterCameraStreamAllocation.AllocateJson`.

| Field | Source |
|---|---|
| `0` StreamUsage | `LiveView` (3), always; not checked against `SupportedStreamUsages` |
| `1` VideoCodec, `5` MaxResolution | the entry chosen from `RateDistortionTradeOffPoints` plus the full sensor per codec (see [the menu](#why-the-menu-is-wider-than-the-published-points)) |
| `4` MinResolution | the smallest resolution the camera listed that fits inside the chosen one, or the chosen one itself |
| `2` MinFrameRate | 30, or the ceiling below when that is lower |
| `3` MaxFrameRate | 120, lowered so `pixels x fps` stays inside `MaxEncodedPixelRate` |
| `6`, `7` Min/MaxBitRate | the chosen entry's `MinBitRate` on both bounds (for the full-sensor entry, the lowest its codec published) |
| `8` KeyFrameInterval | 4000 ms |
| `9` WatermarkEnabled | `false`, sent only when the cluster's `FeatureMap` has Watermark (bit 6) |
| `10` OSDEnabled | `false`, sent only when the cluster's `FeatureMap` has On-Screen Display (bit 7) |

The two settings are mandatory with their feature and absent without it, and a camera answers a request that leaves out a
mandatory one with `INVALID_COMMAND`. Live view asks for the picture without a watermark or on-screen display.

## When a viewer arrives at a camera holding nothing

A camera loses every allocation across a reboot and nothing restores one, so without a stream every viewer would be refused and the media plane could not pull the camera either. Opening a session therefore asks `MatterCameraStreamAllocator` first:

- It re-reads cluster `0x0551`. A stream already held is used as it is. If `AllocatedVideoStreams` is missing from a partial read, nothing is asked, because a one-encoder camera would spend its only encoder on a duplicate.
- The candidates are the combinations the camera published plus its full sensor per codec, widest first. `DYNAMIC_CONSTRAINT_ERROR` and `RESOURCE_EXHAUSTED` move on to the next narrower candidate, logged at info. Any other refusal, or a refusal of the last candidate, ends the attempt and logs the payload and the camera's answer at warning.
- An empty viewport is restored to the sensor and the attempt stops there (see below). The next opening allocates.
- Sound is asked for right after the picture, and only then.
- Viewers arriving together share one allocation. Each waits at most 4 s, under the host's budget for the opening, so a slow camera costs that viewer one refusal and a lower rung while the allocation it started still completes for the next one.

## Bit rate

The request does not read `MaxNetworkBandwidth`. Both bit-rate bounds are the `MinBitRate` the camera published for the chosen picture.

## Viewport repair

`Viewport` (attribute 24) is two corners on the sensor (fields 0 to 3: x1, y1, x2, y2). A camera can report `{0, 0, 0, 0}`, a rectangle with no area.

The allocator restores the viewport only when it is empty (zero or negative width or height) and the camera reports a sensor size. A viewport with area is left alone. The write ends the attempt without an allocation, and the next opening allocates.

## Why the menu is wider than the published points

The menu is the camera's `RateDistortionTradeOffPoints` plus its full sensor (`VideoSensorParams`, attribute 2) for each codec those points name. The codec stays one the camera declared, and the added option inherits that codec's lowest stated `MinBitRate`. A camera that already lists its sensor gets no duplicate.

The derived option is not a promise. Some cameras have a sensor that outruns their encoder, and the camera then refuses it, which moves on to the published options.

## Reading a refusal

The reference cluster implementation validates every range the specification defines and answers `CONSTRAINT_ERROR`, `INVALID_COMMAND` or `INVALID_IN_STATE` for those. `DYNAMIC_CONSTRAINT_ERROR` therefore means the manufacturer's delegate refused values that passed every specification check.

| Status | Meaning | What helps |
|---|---|---|
| `RESOURCE_EXHAUSTED` | the camera has the configuration but no encoder free | wait, or ask for a smaller one |
| `DYNAMIC_CONSTRAINT_ERROR` | nothing in the camera's stream table matches the request | change the request |

A busy encoder is not what `DYNAMIC_CONSTRAINT_ERROR` reports.

## Why a narrow request is the safe one

The reference delegate accepts a request only if the camera's own range contains it: its min frame rate is at or below ours, its max at or above ours, and likewise for resolution and bit rate, with a non-zero key frame interval. Widening a request cannot help and can hurt, because asking for 1 to 30 fps fails a stream that does 15 to 30 while asking for 15 to 15 fits. That is why the resolution span stops at what the camera listed and why the bit rate pins both bounds. A camera can also refuse a combination it published, since nothing links the trade-off points to the stream table the delegate searches. That is a firmware fault a client cannot fix.

## When the camera has no room for a session

`ProvideOffer` answers `RESOURCE_EXHAUSTED` when the provider cannot make another session. A session nobody is playing still occupies that table, and on a camera with one encoder it makes the camera useless to everybody. Ending a session on the camera (`matter.camera.end-session`) frees its encoder. A viewer refused with `RESOURCE_EXHAUSTED` is told the camera is busy, the one refusal a viewer can act on.

## The camera's answer

The camera answers on the controller's WebRTC requestor endpoint, which accepts `Answer`, `ICECandidates` and `End` only for a session it holds. The adapter registers the session from the `ProvideOffer` response, and a camera can send its `Answer` before that response has been handled. So while an offer to a camera is in flight, the camera's signals wait until the offer has either registered its session or failed. Only then is each one checked against the sessions held. Two `End`s held behind the same offer can collide when both
remove their session at once, and the second is then refused. The camera gets a failure status and the adapter logs the
refusal at warning, while the session stays registered until the camera ends it again. This case is refused rather than
queued, because a camera that ends two sessions during a third one's negotiation is not a case worth extra machinery.

## Sound

A session names streams, not tracks. `ProvideOffer` carries a `VideoStreamID` and an `AudioStreamID`, and a session that names only the first arrives as a picture and silence. Sound needs its own allocation, `AudioStreamAllocate` (cluster `0x0551`, command `0x00`), and an arriving viewer's allocation asks for it right after the picture. It is asked of a camera only when it publishes `MicrophoneCapabilities` (attribute `0x07`) and holds nothing in `AllocatedAudioStreams` (attribute `0x10`).

| Field | Source |
|---|---|
| `StreamUsage` | `LiveView`, as for the picture |
| `AudioCodec` | Opus, when `SupportedCodecs` lists it |
| `ChannelCount` | 1 (mono); the camera publishes only a maximum |
| `SampleRate` | the largest legal published rate at or below 48 kHz, or the smallest legal one when every rate it lists is higher |
| `BitDepth` | the same rule at 16 bits |
| `BitRate` | 64000; a refusal is logged at warning with the payload |

Rules for the automatic path:

- Sound is allocated only right after the picture was allocated. A camera that already holds a picture without sound is left alone, because sound may have been declined deliberately.
- Opus or nothing. Only an Opus option is allocated, so a microphone listing only AAC gets no sound.
- Sound never costs the picture. A refusal is logged at warning and the session opens with its picture alone. An opening waits at most 1 s for the answer, and sound still pending after that is named by the next opening, which reads the camera live.
- Sound the camera already holds is kept and named, and a partial read that omits `AllocatedAudioStreams` asks for none.

Each `MicrophoneCapabilities` list is filtered against the command's constraint before anything is chosen: bit depths must be 8, 16, 24 or 32 and sample rates at least 1. The order of the list does not matter. A list with nothing legal left means sound is not proposed.

## Which allocated stream a session names

`AllocatedVideoStreams` and `AllocatedAudioStreams` can hold several entries, each with its `StreamUsage` in field 1. A viewer's session is `LiveView`, so the reader prefers an entry that says so and falls back to the first entry, whatever usage it states, when none says `LiveView`. A session without a `VideoStreamID` is never opened: the opening allocates a picture first, and a camera that holds sound keeps it in the session.
