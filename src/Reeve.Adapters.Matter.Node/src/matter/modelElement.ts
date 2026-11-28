import { ClusterModel, MatterModel, Scope } from '@matter/model';
import { TlvOfModel, type TlvSchema } from '@matter/types';

export class MatterUnmodelledElementError extends Error {
  constructor(message: string) {
    super(message);
    this.name = 'MatterUnmodelledElementError';
  }
}

export interface ModelElement {
  readonly id?: number;
  readonly name: string;
  readonly children: readonly ModelElement[];
  readonly effectiveMetatype?: string;
  readonly listEntry?: ModelElement;
}

export interface ModelScope {
  membersOf(parent: ModelElement): (idOrName: number | string) => ModelElement | undefined;
}

let cached: { model: MatterModel; scope: ModelScope } | undefined;
export function standard(): { model: MatterModel; scope: ModelScope } {
  if (cached === undefined) {
    const model = MatterModel.standard;
    cached = {
      model,
      scope: Scope(model as Parameters<typeof Scope>[0]) as unknown as ModelScope,
    };
  }
  return cached;
}

let extended: { model: MatterModel; scope: ModelScope } | undefined;

export function setEncodingModel(model: MatterModel | undefined): void {
  extended =
    model === undefined
      ? undefined
      : { model, scope: Scope(model as Parameters<typeof Scope>[0]) as unknown as ModelScope };
}

export function encoding(): { model: MatterModel; scope: ModelScope } {
  return extended ?? standard();
}

export function asElement(model: unknown): ModelElement {
  return model as ModelElement;
}

export function tlvOf(element: ModelElement): TlvSchema<unknown> {
  return TlvOfModel(element as unknown as Parameters<typeof TlvOfModel>[0]);
}

export function clusterFor(clusterId: number): ClusterModel {
  const cluster = encoding().model.clusters(clusterId);
  if (cluster === undefined) {
    throw new MatterUnmodelledElementError(
      `cluster ${clusterId} is neither in the Matter data model nor in a loaded vendor pack, so a write cannot be encoded for it`,
    );
  }
  return cluster;
}

export function entryOf(element: ModelElement): ModelElement | undefined {
  return element.listEntry ?? element.children[0];
}

let clusterIndex: Map<number, ClusterModel> | undefined;
function standardClusters(): Map<number, ClusterModel> {
  if (clusterIndex === undefined) {
    clusterIndex = new Map();
    for (const child of standard().model.children) {
      if (child instanceof ClusterModel && child.id !== undefined && !clusterIndex.has(child.id)) {
        clusterIndex.set(child.id, child);
      }
    }
  }
  return clusterIndex;
}

class ElementIndex {
  readonly #byCluster = new Map<number, Map<number, ModelElement>>();

  constructor(private readonly of: (cluster: ClusterModel) => Iterable<{ id?: number }>) {}

  get(clusterId: number, id: number): ModelElement | undefined {
    let ids = this.#byCluster.get(clusterId);
    if (ids === undefined) {
      const cluster = standardClusters().get(clusterId);
      if (cluster === undefined) {
        return undefined;
      }
      ids = new Map();
      for (const element of this.of(cluster)) {
        if (element.id !== undefined && !ids.has(element.id)) {
          ids.set(element.id, asElement(element));
        }
      }
      this.#byCluster.set(clusterId, ids);
    }
    return ids.get(id);
  }
}

const attributes = new ElementIndex(cluster => cluster.attributes);
const events = new ElementIndex(cluster => cluster.events);

export function attributeElement(clusterId: number, attributeId: number): ModelElement | undefined {
  return attributes.get(clusterId, attributeId);
}

export function eventElement(clusterId: number, eventId: number): ModelElement | undefined {
  return events.get(clusterId, eventId);
}
