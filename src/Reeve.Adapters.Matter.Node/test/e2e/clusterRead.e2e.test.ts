import { Environment, ServerNode, Seconds, VendorId } from '@matter/main';
import { OnOffLightDevice } from '@matter/main/devices/on-off-light';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { MatterController } from '../../src/matter/MatterController.js';
import { createControllerNode } from '../../src/matter/controllerNode.js';
import { createClusterReadHandler } from '../../src/session/handlers/clusterRead.js';
import { createReadPayloadCapture } from '../../src/matter/readPayloadCapture.js';

import { E2E_DISCRIMINATOR_SLOTS, nextDiscriminator } from './discriminators.js';
import { closeAll, type Closeable } from './teardown.js';

const PASSCODE = 20202021;
const SLOT = E2E_DISCRIMINATOR_SLOTS.clusterRead;
const DUT_PORT = 0;
const CONTROLLER_PORT = 0;

const ON_OFF_CLUSTER = 0x06;
const ON_OFF_ATTRIBUTE = 0x0000;
const LIGHT_ENDPOINT = 1;

const teardown: Closeable[] = [];

afterEach(async () => {
  await closeAll(teardown);
});

function scratch(name: string): string {
  return `/tmp/reeve-matter-test/${process.pid}-${Date.now()}/${name}`;
}

function readCommand(
  correlationId: string,
  nodeId: bigint,
  attributeIds?: readonly number[],
): { commandKind: string; correlationId: string; payloadJson: string } {
  const attrs = attributeIds === undefined ? '' : `,"attributeIds":[${attributeIds.join(',')}]`;
  return {
    commandKind: 'matter.cluster.read',
    correlationId: 'frame-correlation-id',
    payloadJson: `{"correlationId":"${correlationId}","nodeId":${nodeId},"endpointId":${LIGHT_ENDPOINT},"clusterId":${ON_OFF_CLUSTER}${attrs}}`,
  };
}

async function commissionedPair() {
  const dutEnv = new Environment('dut', Environment.default);
  dutEnv.vars.set('storage.path', scratch('dut'));
  const discriminator = nextDiscriminator(SLOT);
  const dut = await ServerNode.create({
    environment: dutEnv,
    id: 'read-dut',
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

  const captured: { message: string; fields: Record<string, unknown> | undefined }[] = [];
  const controller = new MatterController({
    node: controllerNode,
    log: (_level, message, fields) => captured.push({ message, fields }),
    readPayloadCapture: createReadPayloadCapture({ enabled: true }),
  });

  return { light, nodeId: BigInt(peer.peerAddress!.nodeId), captured, handler: createClusterReadHandler(() => controller) };
}

describe('cluster.read, over a real commissioning', () => {
  let rig: Awaited<ReturnType<typeof commissionedPair>>;

  beforeEach(async () => {
    rig = await commissionedPair();
  });

  it('reads an attribute, answers on the payload correlationId, and keeps answering on a repeat read', async () => {
    const { light, nodeId, captured, handler } = rig;
    const signal = new AbortController().signal;

    const first = await handler(readCommand('payload-id-1', nodeId, [ON_OFF_ATTRIBUTE]), signal);

    expect(first.success).toBe(true);
    expect(first.correlationId).toBe('payload-id-1');

    const firstPayload = JSON.parse(first.payloadJson!) as {
      endpointId: number;
      clusterId: number;
      attributeValuesJson: string;
    };
    expect(firstPayload.endpointId).toBe(LIGHT_ENDPOINT);
    expect(firstPayload.clusterId).toBe(ON_OFF_CLUSTER);
    expect(first.payloadJson).toContain(`"nodeId":${nodeId}`);

    const firstValues = JSON.parse(firstPayload.attributeValuesJson) as Record<string, unknown>;
    expect(firstValues['0']).toBe(false);

    const wildcardFirst = await handler(readCommand('payload-id-2', nodeId), signal);
    const wildcardSecond = await handler(readCommand('payload-id-3', nodeId), signal);

    expect(wildcardFirst.success).toBe(true);
    expect(wildcardSecond.success).toBe(true);

    const valuesOf = (response: { payloadJson?: string }): Record<string, unknown> =>
      JSON.parse(
        (JSON.parse(response.payloadJson!) as { attributeValuesJson: string }).attributeValuesJson,
      ) as Record<string, unknown>;

    const firstWildcard = valuesOf(wildcardFirst);
    const secondWildcard = valuesOf(wildcardSecond);

    expect(Object.keys(firstWildcard).length).toBeGreaterThan(1);
    expect(Object.keys(secondWildcard)).toHaveLength(Object.keys(firstWildcard).length);
    expect(secondWildcard['0']).toBe(false);

    await light.set({ onOff: { onOff: true } });
    const afterChange = valuesOf(await handler(readCommand('payload-id-4', nodeId), signal));
    expect(afterChange['0']).toBe(true);

    const captures = captured.filter(entry => entry.message === 'read payload captured');
    expect(captures.length).toBeGreaterThan(1);

    const onOffCapture = captures.find(
      entry => entry.fields!['clusterId'] === ON_OFF_CLUSTER && entry.fields!['attributeId'] === ON_OFF_ATTRIBUTE,
    );
    expect(onOffCapture, 'the OnOff attribute was read four times and never captured').toBeDefined();
    expect(onOffCapture!.fields!['raw']).toBe('false');
    expect(onOffCapture!.fields!['normalised']).toBe('false');

    const keys = captures.map(entry => `${entry.fields!['clusterId']}:${entry.fields!['attributeId']}`);
    expect(new Set(keys).size).toBe(keys.length);
  });

});

describe('cluster.read, with nothing commissioned', () => {
  it('answers unknown_node for a node that was never commissioned, without throwing', async () => {
    const controllerEnv = new Environment('ctrl-empty', Environment.default);
    controllerEnv.vars.set('storage.path', scratch('ctrl-empty'));
    const controllerNode = await createControllerNode({
      environment: controllerEnv,
      port: CONTROLLER_PORT,
      log: () => {},
    });
    await controllerNode.start();
    teardown.push({ what: 'the controller node', close: () => controllerNode.close() });

    const handler = createClusterReadHandler(() => new MatterController({ node: controllerNode, log: () => {} }));
    const response = await handler(
      readCommand('payload-id-5', 1311768467294899326n, [0]),
      new AbortController().signal,
    );

    expect(response.success).toBe(false);
    expect(response.errorCode).toBe('unknown_node');
    expect(response.correlationId).toBe('payload-id-5');
    expect(response.payloadJson).toContain('"nodeId":1311768467294899326');
  });

  it('answers invalid_payload on the FRAME correlationId when the payload cannot be parsed', async () => {
    const handler = createClusterReadHandler(() => undefined);
    const response = await handler(
      { commandKind: 'matter.cluster.read', correlationId: 'frame-only', payloadJson: '{"nodeId":' },
      new AbortController().signal,
    );

    expect(response.success).toBe(false);
    expect(response.errorCode).toBe('invalid_payload');
    expect(response.correlationId).toBe('frame-only');
  });

  it('answers not_ready rather than throwing when the controller has not hydrated yet', async () => {
    const handler = createClusterReadHandler(() => undefined);
    const response = await handler(readCommand('payload-id-6', 1n, [0]), new AbortController().signal);

    expect(response.success).toBe(false);
    expect(response.errorCode).toBe('not_ready');
    expect(response.correlationId).toBe('payload-id-6');
  });
});
