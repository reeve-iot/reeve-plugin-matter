import { ClusterModel, MatterModel, Model } from '@matter/model';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

const standard = MatterModel.standard;

type Elements = typeof import('../src/matter/modelElement.js');
let elements: Elements;

beforeEach(async () => {
  vi.resetModules();
  elements = await import('../src/matter/modelElement.js');
});

afterEach(() => {
  vi.restoreAllMocks();
});

function getterSpy(prototype: object, name: string): { mock: { calls: unknown[] } } {
  return vi.spyOn(prototype as never, name as never, 'get') as unknown as { mock: { calls: unknown[] } };
}

function buildExpectations() {
  const clusters = [...standard.clusters]
    .filter(cluster => cluster.id !== undefined)
    .map(cluster => {
      const clusterId = cluster.id as number;
      return {
        clusterId,
        attributes: [
          ...([...cluster.attributes].map(a => [a.id as number, standard.clusters(clusterId)?.attributes(a.id as number)] as const)),
          [0xfffd, standard.clusters(clusterId)?.attributes(0xfffd)] as const,
          [0xffff_ffff, standard.clusters(clusterId)?.attributes(0xffff_ffff)] as const,
        ],
        events: [
          ...([...cluster.events].map(e => [e.id as number, standard.clusters(clusterId)?.events(e.id as number)] as const)),
          [0x7fff, standard.clusters(clusterId)?.events(0x7fff)] as const,
        ],
      };
    });
  clusters.push({
    clusterId: 0xfff1_fc10,
    attributes: [
      [0, standard.clusters(0xfff1_fc10)?.attributes(0)] as const,
      [1, standard.clusters(0xfff1_fc10)?.attributes(1)] as const,
    ],
    events: [
      [0, standard.clusters(0xfff1_fc10)?.events(0)] as const,
    ],
  });
  return clusters;
}

const expected = buildExpectations();

describe('attributeElement and eventElement memo', () => {
  it('answer every standard and unmodelled id as the model itself does, on the first and the repeated lookup', () => {
    expect(expected.length).toBeGreaterThan(100);

    for (let pass = 0; pass < 2; pass++) {
      for (const { clusterId, attributes, events } of expected) {
        for (const [id, expectedElement] of attributes) {
          expect(elements.attributeElement(clusterId, id)).toBe(expectedElement);
        }
        for (const [id, expectedElement] of events) {
          expect(elements.eventElement(clusterId, id)).toBe(expectedElement);
        }
      }
    }
  });

  it('answers undefined, not a throw, for an unmodelled attribute and event, repeatedly', () => {
    for (let pass = 0; pass < 2; pass++) {
      expect(elements.attributeElement(0x0006, 0x7777)).toBeUndefined();
      expect(elements.attributeElement(0xfff1_fc10, 0)).toBeUndefined();
      expect(elements.eventElement(0x0006, 0x7777)).toBeUndefined();
      expect(elements.eventElement(0xfff1_fc10, 0)).toBeUndefined();
    }
  });

  it('resolves against the model once per cluster, however many other ids are then asked', () => {
    const clusters = getterSpy(MatterModel.prototype, 'clusters');
    const attributes = getterSpy(ClusterModel.prototype, 'attributes');
    const events = getterSpy(ClusterModel.prototype, 'events');
    const children = getterSpy(Model.prototype, 'children');

    elements.attributeElement(0x0006, 0x0000);
    elements.eventElement(0x0006, 0x0000);
    expect(attributes.mock.calls.length).toBeGreaterThan(0);
    const warm = [clusters, attributes, events].map(spy => spy.mock.calls.length);
    const walked = children.mock.calls.length;

    for (let id = 0; id < 200; id++) {
      elements.attributeElement(0x0006, id);
      elements.attributeElement(0x0006, 0x10000 + id);
      elements.eventElement(0x0006, id);
      elements.attributeElement(0xfff1_0000 + id, 0);
      elements.eventElement(0xfff1_0000 + id, id);
    }
    expect([clusters, attributes, events].map(spy => spy.mock.calls.length)).toEqual(warm);
    expect(children.mock.calls).toHaveLength(walked);
  });
});
