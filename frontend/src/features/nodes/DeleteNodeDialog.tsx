/**
 * DeleteNodeDialog — delete confirmation dialog for the node detail page.
 *
 * Presents a confirmation prompt before calling DELETE /api/nodes/{id}.
 * On confirm: mutation fires; on success the onDeleted callback is called
 *             (caller navigates to /nodes).
 * On error: the mutation hook surfaces a sonner toast; dialog stays open.
 *
 * Design: DiVoid #225 §5.6, §9.3
 * Task: DiVoid node #229
 */

import { ConfirmDialog } from '@/components/common/ConfirmDialog';
import { useDeleteNode } from './mutations';
import type { NodeDetails } from '@/types/divoid';

interface DeleteNodeDialogProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  node: NodeDetails;
  onDeleted: () => void;
}

export function DeleteNodeDialog({
  open,
  onOpenChange,
  node,
  onDeleted,
}: DeleteNodeDialogProps) {
  const mutation = useDeleteNode(node.id);

  const handleConfirm = async () => {
    // mutateAsync rejects on error; catch means error was handled (toast shown by hook).
    // Only call onDeleted when the mutation actually succeeded.
    try {
      await mutation.mutateAsync();
      onOpenChange(false);
      onDeleted();
    } catch {
      // Error toast was already shown by the mutation's onError handler.
      // Keep the dialog open for retry.
    }
  };

  return (
    <ConfirmDialog
      open={open}
      onOpenChange={onOpenChange}
      title="Delete node"
      confirmLabel="Delete"
      pendingLabel="Deleting…"
      isPending={mutation.isPending}
      onConfirm={handleConfirm}
    >
      Delete <span className="font-medium text-foreground">{node.name}</span> (id {node.id})? This
      also removes all its links. This action cannot be undone.
    </ConfirmDialog>
  );
}
