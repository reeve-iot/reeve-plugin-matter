import { ClusterBehavior, Environment, ServerNode, Seconds, VendorId } from '@matter/main';
import { OnOffLightDevice } from '@matter/main/devices/on-off-light';
import {
  AttributeElement,
  ClusterElement,
  ClusterModel,
  CommandElement,
  DatatypeElement,
  FieldElement,
} from '@matter/model';
import { ClusterType } from '@matter/types';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { MatterController } from '../../src/matter/MatterController.js';
import { createControllerNode } from '../../src/matter/controllerNode.js';
import { unloadVendorClusters } from '../../src/matter/vendorModel.js';
import { createClusterInvokeHandler } from '../../src/session/handlers/clusterInvoke.js';
import { createClusterReadHandler } from '../../src/session/handlers/clusterRead.js';
import { createVendorSchemaLoadHandler } from '../../src/session/handlers/vendorSchemaLoad.js';

import { E2E_DISCRIMINATOR_SLOTS, nextDiscriminator } from './discriminators.js';
import { closeAll, type Closeable } from './teardown.js';

const PASSCODE = 20202021;
const SLOT = E2E_DISCRIMINATOR_SLOTS.vendorCluster;
const ACME_EFFECTS = 0xfff1fc10;
const START_EFFECT = 0xfff10000;
const SET_SPEED = 0xfff10001;
const SET_SCENE = 0xfff10002;
const ACTIVE_EFFECT = 0xfff10000;
const LIGHT_ENDPOINT = 1;

interface Step {
  hue: number;
  ms: number;
}
interface Scene {
  steps: Step[];
  final?: Step;
}

const stepFields = () => [
  FieldElement({ id: 0, name: 'Hue', type: 'uint16', conformance: 'M' }),
  FieldElement({ id: 1, name: 'Ms', type: 'uint16', conformance: 'M' }),
];

const deviceModel = new ClusterModel(
  ClusterElement(
    { id: ACME_EFFECTS, name: 'AcmeEffects', classification: 'application' },
    DatatypeElement({ name: 'Step', type: 'struct' }, ...stepFields()),
    AttributeElement({ id: ACTIVE_EFFECT, name: 'ActiveEffect', type: 'uint32', access: 'R V', conformance: 'M', default: 0 }),
    CommandElement(
      { id: START_EFFECT, name: 'StartEffect', direction: 'request', response: 'status', access: 'O', conformance: 'M' },
      FieldElement({ id: 0, name: 'Effect', type: 'uint32', conformance: 'M' }),
      FieldElement({ id: 1, name: 'Transition', type: 'uint16', conformance: 'O' }),
    ),
    CommandElement(
      { id: SET_SPEED, name: 'SetSpeed', direction: 'request', response: 'status', access: 'O', conformance: 'M' },
      FieldElement({ id: 0, name: 'Speed', type: 'uint8', conformance: 'M' }),
    ),
    CommandElement(
      { id: SET_SCENE, name: 'SetScene', direction: 'request', response: 'status', access: 'O', conformance: 'M' },
      FieldElement({ id: 0, name: 'Steps', type: 'list', conformance: 'M' }, FieldElement({ name: 'entry', type: 'Step' })),
      FieldElement({ id: 1, name: 'Final', type: 'Step', conformance: 'O' }),
    ),
  ) as unknown as ClusterModel.Definition,
);

const receivedSpeeds: number[] = [];
const receivedScenes: Scene[] = [];

class AcmeEffectsServer extends ClusterBehavior.for(ClusterType(deviceModel) as ClusterType.Concrete) {
  startEffect(request: { effect: number }): void {
    (this.state as { activeEffect: number }).activeEffect = request.effect;
  }
  setSpeed(request: { speed: number }): void {
    receivedSpeeds.push(request.speed);
  }
  setScene(request: Scene): void {
    receivedScenes.push(request);
  }
}

const teardown: Closeable[] = [];
afterEach(async () => {
  unloadVendorClusters();
  receivedSpeeds.length = 0;
  receivedScenes.length = 0;
  await closeAll(teardown);
});

function scratch(name: string): string {
  return `/tmp/reeve-matter-test/${process.pid}-${Date.now()}/${name}`;
}

const signal = () => new AbortController().signal;

const schemaField = (id: number, name: string, type: { base: string; entry?: string }, optional = false) => ({
  id,
  name,
  type,
  optional,
  nullable: false,
});

const schemaCommand = {
  commandKind: 'matter.vendor-schema.load',
  correlationId: '11111111-2222-3333-4444-555555555555',
  payloadJson: JSON.stringify({
    correlationId: '11111111-2222-3333-4444-555555555555',
    schemaHash: 'e2e',
    clusters: [
      {
        id: ACME_EFFECTS,
        name: 'AcmeEffects',
        attributes: [
          { id: ACTIVE_EFFECT, name: 'ActiveEffect', type: { base: 'uint32' }, writable: false, nullable: false },
        ],
        commands: [
          {
            id: START_EFFECT,
            name: 'StartEffect',
            direction: 'request',
            fields: [schemaField(0, 'Effect', { base: 'uint32' }), schemaField(1, 'Transition', { base: 'uint16' }, true)],
          },
          { id: SET_SPEED, name: 'SetSpeed', direction: 'request', fields: [schemaField(0, 'Speed', { base: 'uint8' })] },
          {
            id: SET_SCENE,
            name: 'SetScene',
            direction: 'request',
            fields: [
              schemaField(0, 'Steps', { base: 'list', entry: 'Step' }),
              schemaField(1, 'Final', { base: 'Step' }, true),
            ],
          },
        ],
        structs: [
          { name: 'Step', fields: [schemaField(0, 'Hue', { base: 'uint16' }), schemaField(1, 'Ms', { base: 'uint16' })] },
        ],
      },
    ],
  }),
};

function invokeCommand(correlationId: string, nodeId: bigint, commandId: number, fields: object) {
  return {
    commandKind: 'matter.cluster.invoke',
    correlationId,
    payloadJson:
      `{"correlationId":"${correlationId}","nodeId":${nodeId},"endpointId":${LIGHT_ENDPOINT},` +
      `"clusterId":${ACME_EFFECTS},"commandId":${commandId},"commandJson":${JSON.stringify(JSON.stringify(fields))}}`,
  };
}

const valuesOf = (response: { payloadJson?: string }): Record<string, unknown> =>
  JSON.parse((JSON.parse(response.payloadJson!) as { attributeValuesJson: string }).attributeValuesJson) as Record<
    string,
    unknown
  >;

async function commissionedPair() {
  const dutEnv = new Environment('dut', Environment.default);
  dutEnv.vars.set('storage.path', scratch('dut'));
  const discriminator = nextDiscriminator(SLOT);
  const dut = await ServerNode.create({
    environment: dutEnv,
    id: 'vendor-dut',
    network: { port: 0 },
    commissioning: { passcode: PASSCODE, discriminator },
    basicInformation: { vendorId: VendorId(0xfff1), vendorName: 'Acme', productId: 0x8001, productName: 'Acme Strip' },
  });
  const light = await dut.add(OnOffLightDevice.with(AcmeEffectsServer), { id: 'light' });
  await dut.start();
  teardown.push({ what: 'the DUT node', close: () => dut.close() });

  const controllerEnv = new Environment('ctrl', Environment.default);
  controllerEnv.vars.set('storage.path', scratch('ctrl'));
  const controllerNode = await createControllerNode({ environment: controllerEnv, port: 0, log: () => {} });
  await controllerNode.start();
  teardown.push({ what: 'the controller node', close: () => controllerNode.close() });
  const peer = await controllerNode.peers.commission({
    passcode: PASSCODE,
    longDiscriminator: discriminator,
    timeout: Seconds(60),
  });

  const controller = new MatterController({ node: controllerNode, log: () => {} });
  const statuses: string[][] = [];
  const invoke = controller.invokeCommand.bind(controller);
  controller.invokeCommand = async (...args) => {
    const outcome = await invoke(...args);
    statuses.push(outcome.statuses.map(s => s.status));
    return outcome;
  };

  return { controller, statuses, light, nodeId: BigInt(peer.peerAddress!.nodeId) };
}

describe('a manufacturer cluster on a commissioned device', () => {
  let rig: Awaited<ReturnType<typeof commissionedPair>>;

  beforeEach(async () => {
    rig = await commissionedPair();
  });

  it('is unmodelled before the schema load and invokable after it', async () => {
    const { controller, statuses, light, nodeId } = rig;
    const invoke = createClusterInvokeHandler(() => controller);

    const refused = await invoke(invokeCommand('inv-0', nodeId, SET_SPEED, { '0': 200 }), signal());
    expect(refused).toMatchObject({ success: false, errorCode: 'unmodelled_element', correlationId: 'inv-0' });
    expect(statuses).toEqual([]);

    const loaded = await createVendorSchemaLoadHandler()(schemaCommand, signal());
    expect(loaded.success).toBe(true);
    expect((JSON.parse(loaded.payloadJson!) as { clusters: unknown }).clusters).toEqual([
      { id: ACME_EFFECTS, status: 'loaded' },
    ]);

    const speed = await invoke(invokeCommand('inv-1', nodeId, SET_SPEED, { '0': 200 }), signal());
    expect(speed).toMatchObject({ success: true, correlationId: 'inv-1' });
    expect(statuses.shift()).toEqual(['SUCCESS']);
    expect(receivedSpeeds).toEqual([200]);

    const effect = await invoke(invokeCommand('inv-2', nodeId, START_EFFECT, { '0': 4 }), signal());
    expect(effect).toMatchObject({ success: true, correlationId: 'inv-2' });
    expect(statuses.shift()).toEqual(['SUCCESS']);
    expect((light.stateOf(AcmeEffectsServer) as { activeEffect: number }).activeEffect).toBe(4);

    const scene = await invoke(
      invokeCommand('inv-3', nodeId, SET_SCENE, {
        '0': [
          { '0': 10, '1': 500 },
          { '0': 20, '1': 250 },
        ],
        '1': { '0': 30, '1': 100 },
      }),
      signal(),
    );
    expect(scene).toMatchObject({ success: true, correlationId: 'inv-3' });
    expect(statuses.shift()).toEqual(['SUCCESS']);
    expect(receivedScenes).toEqual([
      {
        steps: [
          { hue: 10, ms: 500 },
          { hue: 20, ms: 250 },
        ],
        final: { hue: 30, ms: 100 },
      },
    ]);

    const read = await createClusterReadHandler(() => controller)(
      {
        commandKind: 'matter.cluster.read',
        correlationId: '22222222-2222-3333-4444-555555555555',
        payloadJson:
          `{"correlationId":"22222222-2222-3333-4444-555555555555","nodeId":${nodeId},` +
          `"endpointId":${LIGHT_ENDPOINT},"clusterId":${ACME_EFFECTS}}`,
      },
      signal(),
    );
    expect(read.success).toBe(true);
    expect(valuesOf(read)[String(ACTIVE_EFFECT)]).toBe(4);
  });
});
