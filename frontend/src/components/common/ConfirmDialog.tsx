import type { ReactNode } from 'react';
import * as Dialog from '@radix-ui/react-dialog';
import { Trash2 } from 'lucide-react';
import { ModalDialog } from '@/components/common/ModalDialog';

interface ConfirmDialogProps {
  /** Whether the dialog is shown. */
  open: boolean;
  /** Receives false when the user dismisses the dialog. */
  onOpenChange: (open: boolean) => void;
  /** Heading that names the destructive action. */
  title: string;
  /** Text of the confirming button. */
  confirmLabel: string;
  /** Text of the confirming button while the action runs. */
  pendingLabel: string;
  /** Disables the confirming button while the action runs. */
  isPending: boolean;
  /** Disables the confirming button while the action must not start yet. */
  isBlocked?: boolean;
  /** Runs the action; the caller decides when to close. */
  onConfirm: () => void;
  /** What will happen, read out as the dialog description. */
  children: ReactNode;
}

/** Modal confirmation for a destructive action; focus returns to the element that opened it. */
export function ConfirmDialog({
  open,
  onOpenChange,
  title,
  confirmLabel,
  pendingLabel,
  isPending,
  isBlocked = false,
  onConfirm,
  children,
}: ConfirmDialogProps) {
  return (
    <ModalDialog open={open} onOpenChange={onOpenChange} title={title} titleClassName="text-destructive">
      <Dialog.Description asChild>
        <div className="text-sm text-muted-foreground mb-6">{children}</div>
      </Dialog.Description>

      <div className="flex justify-end gap-2">
        <Dialog.Close asChild>
          <button
            type="button"
            className="h-9 px-4 rounded-md border border-border text-sm hover:bg-muted transition-colors"
          >
            Cancel
          </button>
        </Dialog.Close>
        <button
          type="button"
          onClick={onConfirm}
          disabled={isPending || isBlocked}
          className="inline-flex items-center gap-1.5 h-9 px-4 rounded-md bg-destructive text-destructive-foreground text-sm font-medium hover:opacity-90 disabled:opacity-50 disabled:cursor-not-allowed transition-opacity"
        >
          <Trash2 size={14} aria-hidden="true" />
          {isPending ? pendingLabel : confirmLabel}
        </button>
      </div>
    </ModalDialog>
  );
}
