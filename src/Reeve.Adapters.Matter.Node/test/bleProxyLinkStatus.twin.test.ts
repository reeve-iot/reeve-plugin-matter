import { describe } from 'vitest';

import { BleProxyErrorReasons, buildBleProxyLinkStatusPayload } from '../src/protocol/bleProxyLinkStatusPayload.js';
import { pinCases } from './support/wireFixtures.js';

const AT = '2026-09-30T09:00:00.000Z';

describe('the matterBleProxyLinkStatus payload the C# record is tested against', () => {
  pinCases('ble-proxy-link-status', {
    connected: () => buildBleProxyLinkStatusPayload({ isConnected: true }, AT),
    untrusted: () => buildBleProxyLinkStatusPayload({ isConnected: false, errorReason: BleProxyErrorReasons.CertificateUntrusted }, AT),
    insecure: () => buildBleProxyLinkStatusPayload({ isConnected: false, errorReason: BleProxyErrorReasons.PlainTransportRefused }, AT),
    unconfigured: () => buildBleProxyLinkStatusPayload({ isConnected: false }, AT),
  });
});
