import { NetworkServer } from '@matter/main';
import { Invoke } from '@matter/protocol';
import { describe, expect, it } from 'vitest';

import { controllerNetworkConfig } from '../src/matter/controllerNode.js';
import { schemaForCommand } from '../src/matter/valueToTlv.js';

const WEB_RTC_TRANSPORT_PROVIDER = 0x0553;
const SOLICIT_OFFER = 0x00;
const PROVIDE_OFFER = 0x02;
const PROVIDE_ANSWER = 0x04;
const PROVIDE_ICE_CANDIDATES = 0x05;
const END_SESSION = 0x06;

describe('the command model decides which invokes need a large-payload session', () => {
  it.each([
    ['SolicitOffer', SOLICIT_OFFER],
    ['ProvideOffer', PROVIDE_OFFER],
    ['ProvideAnswer', PROVIDE_ANSWER],
    ['ProvideIceCandidates', PROVIDE_ICE_CANDIDATES],
    ['EndSession', END_SESSION],
  ])('reports %s as largeMessage', (name, commandId) => {
    const command = schemaForCommand(WEB_RTC_TRANSPORT_PROVIDER, commandId);

    expect(command.element.name).toBe(name);
    expect(command.largeMessage).toBe(true);
  });

  it.each([
    ['OnOff.On', 0x0006, 0x01],
    ['AdministratorCommissioning.OpenCommissioningWindow', 0x003c, 0x00],
  ])('does not report %s as largeMessage', (_name, clusterId, commandId) => {
    expect(schemaForCommand(clusterId, commandId).largeMessage).toBe(false);
  });
});

describe('the controller may open an outgoing TCP channel', () => {
  it('resolves its own network config to outgoing TCP and no listener', () => {
    const resolved = NetworkServer.resolveTcpConfig(controllerNetworkConfig(5550).tcp);

    expect(resolved.outgoing).toBe(true);
    expect(resolved.incoming).toBe(false);
  });

  it('would have no TCP at all without that config', () => {
    expect(NetworkServer.resolveTcpConfig(undefined)).toMatchObject({ incoming: false, outgoing: false });
  });
});

describe("matter.js cannot infer largeMessage for this adapter's invokes", () => {
  it('classifies a requestId-bearing command entry as legacy', () => {
    expect(Invoke.isLegacy({ command: { requestId: PROVIDE_OFFER } } as never)).toBe(true);
  });

  it('does not classify a named command entry as legacy', () => {
    expect(Invoke.isLegacy({ command: 'ProvideOffer' } as never)).toBe(false);
  });
});
