import { CameraAvStreamManagement } from '@matter/main/clusters';

export const PROBE_CAMERA_STREAM_MANAGEMENT = {
  videoSensorParams: { sensorWidth: 1920, sensorHeight: 1080, maxFps: 30 },
  minViewportResolution: { width: 640, height: 360 },
  viewport: { x1: 0, y1: 0, x2: 1920, y2: 1080 },
  microphoneCapabilities: {
    maxNumberOfChannels: 1,
    supportedCodecs: [CameraAvStreamManagement.AudioCodec.Opus],
    supportedSampleRates: [48000],
    supportedBitDepths: [16],
  },
};
