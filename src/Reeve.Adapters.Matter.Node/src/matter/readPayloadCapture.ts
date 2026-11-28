const DENIED_CLUSTERS: ReadonlySet<number> = new Set([
  0x003e,
  0x0031,
  0x0046,
]);

const MAX_VALUE_CHARS = 512;

const DEFAULT_LIMIT = 200;

export interface ReadPayloadCaptureOptions {
  readonly enabled: boolean;
  readonly limit?: number;
}

export interface ReadPayloadCapture {
  offer(
    clusterId: number,
    attributeId: number,
    raw: unknown,
    normalised: unknown,
  ): Record<string, unknown> | undefined;
}

export function createReadPayloadCapture(options: ReadPayloadCaptureOptions): ReadPayloadCapture {
  const limit = options.limit ?? DEFAULT_LIMIT;
  const seen = new Set<string>();

  return {
    offer(clusterId, attributeId, raw, normalised) {
      if (!options.enabled) return undefined;
      if (DENIED_CLUSTERS.has(clusterId)) return undefined;
      if (seen.size >= limit) return undefined;

      const key = `${clusterId}:${attributeId}`;
      if (seen.has(key)) return undefined;
      seen.add(key);

      return {
        clusterId,
        attributeId,
        raw: describeValue(raw),
        normalised: describeValue(normalised),
      };
    },
  };
}

function describeValue(value: unknown): string {
  let rendered: string;
  try {
    rendered =
      JSON.stringify(value, (_key, item: unknown) =>
        typeof item === 'bigint' ? `${item.toString()}n` : item,
      ) ?? 'undefined';
  } catch (error) {
    return `<unrenderable: ${error instanceof Error ? error.name : 'error'}>`;
  }

  return rendered.length > MAX_VALUE_CHARS ? `<elided, ${rendered.length} chars>` : rendered;
}
