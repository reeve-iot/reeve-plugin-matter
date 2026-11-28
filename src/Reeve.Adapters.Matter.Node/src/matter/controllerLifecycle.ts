import type { ServerNode } from '@matter/main';

export async function startControllerNode(
  node: ServerNode,
  narrowPeers: (node: ServerNode) => Promise<void>,
): Promise<void> {
  await narrowPeers(node);
  await node.start();
}

export async function closeControllerStorage(
  closeStore: () => Promise<void>,
  closeManager: () => Promise<void>,
  closeDcl: () => Promise<void>,
): Promise<void> {
  await closeStore();
  await closeManager();
  await closeDcl();
}
