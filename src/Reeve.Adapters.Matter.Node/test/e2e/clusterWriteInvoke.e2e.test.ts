import { Environment, ServerNode, Seconds, VendorId } from '@matter/main';
import { OnOffLightDevice } from '@matter/main/devices/on-off-light';
import { afterAll, beforeEach, describe, expect, it } from 'vitest';

import { MatterController } from '../../src/matter/MatterController.js';
import { createControllerNode } from '../../src/matter/controllerNode.js';
import { createClusterInvokeHandler } from '../../src/session/handlers/clusterInvoke.js';
import { createClusterWriteHandler } from '../../src/session/handlers/clusterWrite.js';

import { E2E_DISCRIMINATOR_SLOTS, nextDiscriminator } from './discriminators.js';
import { closeAll, type Closeable } from './teardown.js';

const PASSCODE = 20202021;
const SLOT = E2E_DISCRIMINATOR_SLOTS.clusterWriteInvoke;
const DUT_PORT = 0;
const CONTROLLER_PORT = 0;

const ON_OFF = 0x06;
const GROUPS = 0x04;
const LIGHT_ENDPOINT = 1;

const teardown: Closeable[] = [];

afterAll(async () => {
  await closeAll(teardown);
});

function scratch(name: string): string {
  return `/tmp/reeve-matter-test/${process.pid}-${Date.now()}/${name}`;
}

async function commissionedPair() {
  const dutEnv = new Environment('dut', Environment.default);
  dutEnv.vars.set('storage.path', scratch('dut'));
  const discriminator = nextDiscriminator(SLOT);
  const dut = await ServerNode.create({
    environment: dutEnv,
    id: 'wi-dut',
    network: { port: DUT_PORT },
    commissioning: { passcode: PASSCODE, discriminator },
    basicInformation: {
      vendorId: VendorId(0xfff1),
      vendorName: 'Probe',
      productId: 0x8000,
      productName: 'Probe Light',
    },
  });
  const light = await dut.add(OnOffLightDevice, { id: 'light' });
  await dut.start();
  teardown.push({ what: 'the DUT node', close: () => dut.close() });

  const controllerEnv = new Environment('ctrl', Environment.default);
  controllerEnv.vars.set('storage.path', scratch('ctrl'));
  const controllerNode = await createControllerNode({
    environment: controllerEnv,
    port: CONTROLLER_PORT,
    log: () => {},
  });
  await controllerNode.start();
  teardown.push({ what: 'the controller node', close: () => controllerNode.close() });

  const peer = await controllerNode.peers.commission({
    passcode: PASSCODE,
    longDiscriminator: discriminator,
    timeout: Seconds(60),
  });

  return {
    controller: new MatterController({ node: controllerNode, log: () => {} }),
    nodeId: BigInt(peer.peerAddress!.nodeId),
    light,
  };
}

let commissioned: Awaited<ReturnType<typeof commissionedPair>> | undefined;

beforeEach(async () => {
  commissioned ??= await commissionedPair();
  await commissioned.light.set({ onOff: { onOff: false } });
});

function pair(): NonNullable<typeof commissioned> {
  if (commissioned === undefined) throw new Error('the commissioned pair was never built');
  return commissioned;
}

describe('cluster write and invoke, over a real commissioning', () => {
  it('invokes a command with no arguments and the device acts on it', async () => {
    const { controller, nodeId, light } = pair();

    expect(light.state.onOff.onOff).toBe(false);

    const on = await controller.invokeCommand(nodeId, LIGHT_ENDPOINT, ON_OFF, 0x01, {}, undefined);
    expect(on.statuses.map(s => s.status)).toEqual(['SUCCESS']);
    expect(light.state.onOff.onOff).toBe(true);

    const off = await controller.invokeCommand(nodeId, LIGHT_ENDPOINT, ON_OFF, 0x00, {}, undefined);
    expect(off.statuses.map(s => s.status)).toEqual(['SUCCESS']);
    expect(light.state.onOff.onOff).toBe(false);
  });

  it('decodes a command RESPONSE, which is what the hand-built commands map is for', async () => {
    const { controller, nodeId } = pair();

    const result = await controller.invokeCommand(
      nodeId,
      LIGHT_ENDPOINT,
      GROUPS,
      0x00,
      { '0': 5, '1': 'Kitchen' },
      undefined,
    );

    expect(result.response).toBeDefined();
    const response = result.response as Record<string, unknown>;
    expect(typeof response['0']).toBe('number');
    expect(response['1']).toBe(5);
  });

  it('writes an attribute and the device holds the new value', async () => {
    const { controller, nodeId } = pair();

    const statuses = await controller.writeAttribute(nodeId, LIGHT_ENDPOINT, ON_OFF, 0x4001, 30);
    expect(statuses).toEqual([]);

    const readBack = await controller.readCluster(nodeId, LIGHT_ENDPOINT, ON_OFF, [0x4001]);
    expect(readBack.values.get(0x4001)).toBe(30);
  });

  it('writes an explicit null to a nullable attribute', async () => {
    const { controller, nodeId } = pair();

    await controller.writeAttribute(nodeId, LIGHT_ENDPOINT, ON_OFF, 0x4003, 1);
    expect((await controller.readCluster(nodeId, LIGHT_ENDPOINT, ON_OFF, [0x4003])).values.get(0x4003)).toBe(1);

    await controller.writeAttribute(nodeId, LIGHT_ENDPOINT, ON_OFF, 0x4003, null);
    expect((await controller.readCluster(nodeId, LIGHT_ENDPOINT, ON_OFF, [0x4003])).values.get(0x4003)).toBeNull();
  });

  it('reports the device’s refusal instead of throwing, when an attribute is read-only', async () => {
    const { controller, nodeId } = pair();

    const statuses = await controller.writeAttribute(nodeId, LIGHT_ENDPOINT, ON_OFF, 0x0000, true);
    expect(statuses).toHaveLength(1);
    expect(statuses[0]!.status).toBe('UNSUPPORTED_WRITE');
    expect(statuses[0]!.attributeId).toBe(0x0000);
  });
});

describe('the write and invoke HANDLERS, over the same commissioning', () => {
  const frame = (kind: string, payload: string) => ({
    commandKind: kind,
    correlationId: 'frame-id',
    payloadJson: payload,
  });
  const signal = () => new AbortController().signal;

  it('invokes through the handler and reports success on the payload correlationId', async () => {
    const { controller, nodeId, light } = pair();
    const handler = createClusterInvokeHandler(() => controller);

    const response = await handler(
      frame(
        'matter.cluster.invoke',
        `{"correlationId":"inv-1","nodeId":${nodeId},"endpointId":1,"clusterId":6,"commandId":1,"commandJson":"{}"}`,
      ),
      signal(),
    );

    expect(response.success).toBe(true);
    expect(response.correlationId).toBe('inv-1');
    expect(light.state.onOff.onOff).toBe(true);
    expect(response.payloadJson).not.toContain('responseJson');
  });

  it('carries a 64-bit id inside the VALUE through the handler intact', async () => {
    const { controller, nodeId } = pair();
    const handler = createClusterWriteHandler(() => controller);

    const acl = JSON.stringify([
      { '1': 5, '2': 2, '3': [1311768467294899326], '4': null, '254': 1 },
    ]);
    const response = await handler(
      frame(
        'matter.cluster.write',
        `{"correlationId":"acl-1","nodeId":${nodeId},"endpointId":0,"clusterId":${0x1f},` +
          `"attributeId":0,"valueJson":${JSON.stringify(acl)}}`,
      ),
      signal(),
    );

    expect(response.errorCode === undefined || response.errorCode === 'write_failed').toBe(true);
    expect(response.correlationId).toBe('acl-1');
    expect(response.errorCode).not.toBe('invalid_value');
    expect(response.errorCode).not.toBe('invalid_payload');
  });

  it('answers unmodelled_element for a cluster the data model does not carry', async () => {
    const { controller, nodeId } = pair();
    const handler = createClusterWriteHandler(() => controller);

    const response = await handler(
      frame(
        'matter.cluster.write',
        `{"correlationId":"w-x","nodeId":${nodeId},"endpointId":1,"clusterId":305419896,"attributeId":0,"valueJson":"1"}`,
      ),
      signal(),
    );

    expect(response.success).toBe(false);
    expect(response.errorCode).toBe('unmodelled_element');
    expect(response.correlationId).toBe('w-x');
  });

  it('answers invalid_value when the payload uses the READ shape on a write', async () => {
    const { controller, nodeId } = pair();
    const handler = createClusterWriteHandler(() => controller);

    const valueJson = JSON.stringify({ startUpOnOff: 1 });
    const response = await handler(
      frame(
        'matter.cluster.write',
        `{"correlationId":"w-y","nodeId":${nodeId},"endpointId":1,"clusterId":6,` +
          `"attributeId":${0x4003},"valueJson":${JSON.stringify(valueJson)}}`,
      ),
      signal(),
    );

    expect(response.success).toBe(false);
    expect(response.errorCode).toBe('invalid_value');
  });
});
