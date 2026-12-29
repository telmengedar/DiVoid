import { useRef, type ReactNode } from 'react';
import * as Dialog from '@radix-ui/react-dialog';
import { X, Trash2 } from 'lucide-react';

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
  const opener = useRef<HTMLElement | null>(null);

  return (
    <Dialog.Root open={open} onOpenChange={onOpenChange}>
      <Dialog.Portal>
        <Dialog.Overlay className="fixed inset-0 bg-black/40 z-40 data-[state=open]:animate-in data-[state=closed]:animate-out data-[state=closed]:fade-out-0 data-[state=open]:fade-in-0" />
        <Dialog.Content
          className="fixed z-50 left-1/2 top-1/2 -translate-x-1/2 -translate-y-1/2 w-full max-w-sm bg-background border border-border rounded-lg shadow-lg p-6 focus:outline-none data-[state=open]:animate-in data-[state=closed]:animate-out data-[state=closed]:fade-out-0 data-[state=open]:fade-in-0 data-[state=closed]:zoom-out-95 data-[state=open]:zoom-in-95"
          onOpenAutoFocus={() => {
            opener.current = document.activeElement instanceof HTMLElement ? document.activeElement : null;
          }}
          onCloseAutoFocus={(event) => {
            event.preventDefault();
            opener.current?.focus();
          }}
        >
          <div className="flex items-start justify-between mb-4">
            <Dialog.Title className="text-base font-semibold text-destructive">
              {title}
            </Dialog.Title>
            <Dialog.Close asChild>
              <button
                aria-label="Close dialog"
                className="rounded-md p-1 text-muted-foreground hover:text-foreground hover:bg-muted transition-colors"
              >
                <X size={16} aria-hidden="true" />
              </button>
            </Dialog.Close>
          </div>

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
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  );
}
