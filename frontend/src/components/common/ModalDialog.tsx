import { useRef, type ReactNode } from 'react';
import * as Dialog from '@radix-ui/react-dialog';
import { X } from 'lucide-react';
import { cn } from '@/lib/cn';

interface ModalDialogProps {
  /** Whether the dialog is shown. */
  open: boolean;
  /** Receives false when the user dismisses the dialog. */
  onOpenChange: (open: boolean) => void;
  /** Heading of the dialog. */
  title: string;
  /** Ways to leave: all of them, only explicit buttons, or none for now. */
  closeBy?: 'any' | 'button' | 'none';
  /** Additional classes of the heading. */
  titleClassName?: string;
  /** Additional classes of the panel. */
  className?: string;
  /** Body of the dialog, including its description. */
  children: ReactNode;
}

/** Shared modal frame with heading and close button; focus returns to the element that opened it. */
export function ModalDialog({
  open,
  onOpenChange,
  title,
  closeBy = 'any',
  titleClassName,
  className,
  children,
}: ModalDialogProps) {
  const opener = useRef<HTMLElement | null>(null);
  const keepOpen = (event: Event) => {
    if (closeBy !== 'any') event.preventDefault();
  };

  return (
    <Dialog.Root open={open} onOpenChange={onOpenChange}>
      <Dialog.Portal>
        <Dialog.Overlay className="fixed inset-0 bg-black/40 z-40 data-[state=open]:animate-in data-[state=closed]:animate-out data-[state=closed]:fade-out-0 data-[state=open]:fade-in-0" />
        <Dialog.Content
          className={cn(
            'fixed z-50 left-1/2 top-1/2 -translate-x-1/2 -translate-y-1/2 w-full max-w-sm bg-background border border-border rounded-lg shadow-lg p-6 focus:outline-none data-[state=open]:animate-in data-[state=closed]:animate-out data-[state=closed]:fade-out-0 data-[state=open]:fade-in-0 data-[state=closed]:zoom-out-95 data-[state=open]:zoom-in-95',
            className,
          )}
          onEscapeKeyDown={keepOpen}
          onInteractOutside={keepOpen}
          onOpenAutoFocus={() => {
            opener.current = document.activeElement instanceof HTMLElement ? document.activeElement : null;
          }}
          onCloseAutoFocus={(event) => {
            event.preventDefault();
            opener.current?.focus();
          }}
        >
          <div className="flex items-start justify-between mb-4">
            <Dialog.Title className={cn('text-base font-semibold', titleClassName)}>
              {title}
            </Dialog.Title>
            <Dialog.Close asChild>
              <button
                aria-label="Close dialog"
                disabled={closeBy === 'none'}
                className="rounded-md p-1 text-muted-foreground hover:text-foreground hover:bg-muted transition-colors disabled:opacity-50"
              >
                <X size={16} aria-hidden="true" />
              </button>
            </Dialog.Close>
          </div>
          {children}
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  );
}
