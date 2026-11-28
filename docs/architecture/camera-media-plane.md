# A Matter camera on the shared media plane

Reeve can put a shared media server (MediaMTX) between a camera and its viewers, described in the Reeve [camera media documentation](https://github.com/reeve-iot/reeve/blob/main/docs/architecture/camera-media.md) and, for the host-negotiated route, [camera WebRTC signalling](https://github.com/reeve-iot/reeve/blob/main/docs/architecture/camera-webrtc-signalling.md). Most cameras reach it by being dialled: the plugin hands the host an address and the plane opens it itself. A Matter camera has no such address. The fabric is the only way to reach it, and this plugin holds the fabric.

So the plugin declares the other shape. `ICameraPlaneIngestSource.GetPlaneIngestAsync` answers `CameraPlaneIngest.HostNegotiated`, meaning the plane cannot dial the camera and the host pulls it instead.

## What happens

The plane is registered with the backend's own ingest address as the source. When the first viewer reads the path, the plane offers to that address, and the backend relays the offer to the camera the way it relays a browser's: `ProvideOffer` over the fabric, through the adapter, to the device. The camera's answer comes back the same way and is handed to the plane.

The backend carries no media. It relays SDP and candidates, and the picture goes from the camera to the media server directly and from there to every viewer. Cameras often have one encoder, so without the plane a second viewer is refused. With it, the camera has exactly one session, held by the plane, and viewers read from that.

The answer must carry its candidates. The plane applies an answer once and takes nothing afterwards. The host buffers candidates that arrive for 750 ms after the answer and splices them in, and later ones are lost.

## When the plugin declares nothing

- This replica does not hold the adapter session. The check is strict: the answer must be `Local`, not `Unknown` or `NoSession`. `CanNegotiateAsync` fails open for the same probe, because a wrong answer there costs one viewer an honest refusal. A wrong answer here writes this replica's own address into the media server's shared configuration. The host then recreates a path whose source changed, which ends the viewers already on it, and two replicas that disagree about who holds the fabric would take turns evicting each other's viewers.
- The device is not a camera, or its commissioned endpoint has no WebRTC provider cluster.

A null answer is not a failure. The host falls back to the transport the camera had, a session negotiated directly with the viewer. Nothing is read off the device to answer, because the question is asked on every viewer's first frame and a live attribute read there blanks a page for a camera that is merely asleep.

The device panel's diagnostic strip (Advanced mode) says which hop answered: from the media plane or from the camera.

## Budgets

The plugin allows a single `ProvideOffer` 45 seconds. On the plane path the host's ingest budget ends the wait sooner: 12 seconds by default, two seconds under the plane's `cameras.mediaPlane.readTimeout`. Reeve accepts that setting only from 10 to 16 seconds, so the budget is at most 14 seconds, and a camera that needs longer cannot be served through the plane. Raising the setting lengthens every other read the media server does. The 45 seconds also applies to the direct path, where the viewer negotiates with the camera. See the Reeve [media plane operations guide](https://github.com/reeve-iot/reeve/blob/main/docs/operations/media-plane.md).

Missing the budget costs one viewer one click. The host's path is registered on demand and dialled once per reader arrival, and the device is not asked again until somebody watches again. It does cost an encoder once: a `ProvideOffer` cut off mid-invoke was already on its way, so the camera allocates a session and answers into nobody's hands. The invoke is therefore not cancelled. The caller stops waiting, and whatever the camera reports afterwards is handed straight back with `EndSession`.

## Known limit

The plane's source names one replica's pod address. After a reschedule the path dials an address nobody answers, until a viewer whose request lands on the current owner rewrites it. None of this is reached on an installation with no media plane configured.
