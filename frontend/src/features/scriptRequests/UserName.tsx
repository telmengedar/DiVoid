import { userLabelOf } from '@/features/apiKeys/apiKeyRows';
import { useWhoami } from '@/features/auth/useWhoami';
import { PlainText } from './PlainText';
import { useUser } from './useScriptRequests';

/** Names a user by name and id where the session may read users, by id otherwise.
 * @param id User to name.
 */
export function UserName({ id }: { id: number }) {
  const whoami = useWhoami();
  const user = useUser(id, whoami.data?.permissions.includes('admin') ?? false);
  return <PlainText text={user.data ? userLabelOf(user.data) : `User id ${id}`} />;
}
