import { TlvOfModel, type TlvSchema } from '@matter/types';

import type { ModelElement } from './modelElement.js';

interface BitmapTable {
  encode(flags: Record<string, unknown>): number;
  decode(value: number): Record<string, boolean>;
}

interface MaybeBitmapWrapper {
  bitmapSchema?: BitmapTable;
}

export function bitmapTableOf(element: ModelElement, schema: TlvSchema<unknown>): BitmapTable | undefined {
  if (element.effectiveMetatype !== 'bitmap') {
    return undefined;
  }
  const table = (schema as unknown as MaybeBitmapWrapper).bitmapSchema;
  return typeof table?.encode === 'function' && typeof table.decode === 'function' ? table : undefined;
}

export function bitmapTableFor(element: ModelElement): BitmapTable | undefined {
  if (element.effectiveMetatype !== 'bitmap') {
    return undefined;
  }
  return bitmapTableOf(element, TlvOfModel(element as unknown as Parameters<typeof TlvOfModel>[0]));
}

export class MatterUnmodelledBitsError extends Error {
  constructor(message: string) {
    super(message);
    this.name = 'MatterUnmodelledBitsError';
  }
}

export function flagsFromNumber(table: BitmapTable, value: number, where: string): Record<string, boolean> {
  const flags = table.decode(value);
  const roundTrip = table.encode(flags);
  if (roundTrip !== value) {
    throw new MatterUnmodelledBitsError(
      `${where}: bits 0x${(value ^ roundTrip).toString(16)} are not in the Matter data model for this ` +
        'field, and matter.js has no way to encode a bit it does not name',
    );
  }
  return flags;
}

export function numberFromFlags(table: BitmapTable, flags: Record<string, unknown>): number {
  return table.encode(flags);
}
