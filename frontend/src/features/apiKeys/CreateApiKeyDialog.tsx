import { useRef, useState } from 'react';
import { ModalDialog } from '@/components/common/ModalDialog';
import type { CreatedApiKey, UserDetails } from '@/types/divoid';
import { CreateApiKeyForm } from './CreateApiKeyForm';
import { CreatedApiKeyView } from './CreatedApiKeyView';
import { useCreateApiKey, type ApiKeyRequest } from './useApiKeys';

interface CreateApiKeyDialogProps {
  /** All users; disabled ones are not offered. */
  users: UserDetails[];
  /** Leaves the dialog and forgets a created key. */
  onClose: () => void;
}

/** Creates an API key and shows it once; the key is held only as long as this is mounted. */
export function CreateApiKeyDialog({ users, onClose }: CreateApiKeyDialogProps) {
  const [created, setCreated] = useState<CreatedApiKey>();
  const create = useCreateApiKey(setCreated);
  const request = create.variables;
  const isSending = useRef(false);

  const submit = (next: ApiKeyRequest) => {
    if (isSending.current) return;
    isSending.current = true;
    create.mutate(next, {
      onSettled: () => {
        isSending.current = false;
      },
    });
  };

  return (
    <ModalDialog
      open
      onOpenChange={onClose}
      title={created ? 'API key created' : 'Create API key'}
      closeBy={created ? 'button' : create.isPending ? 'none' : 'any'}
      className="max-w-md max-h-[90vh] overflow-y-auto"
    >
      {created && request ? (
        <CreatedApiKeyView
          created={created}
          userLabel={request.userLabel}
          isEndRequested={request.parameters.expiresAt !== undefined}
        />
      ) : (
        <CreateApiKeyForm
          users={users.filter((user) => user.enabled)}
          isPending={create.isPending}
          onSubmit={submit}
        />
      )}
    </ModalDialog>
  );
}
