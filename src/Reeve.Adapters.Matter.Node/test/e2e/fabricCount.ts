import { FabricManager } from '@matter/protocol';
import type { ServerNode } from '@matter/main';

import type { MatterController } from '../../src/matter/MatterController.js';

export function fabricCount(controller: MatterController): number {
  const node = (controller as unknown as { node: ServerNode }).node;
  return node.env.get(FabricManager).length;
}
