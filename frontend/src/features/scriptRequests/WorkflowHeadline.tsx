import { PlainText } from './PlainText';

const BRANCH_PREFIX = 'workflow/';

interface WorkflowHeadlineProps {
  /** Repository whose workflow files change. */
  repository: string;
  /** Branch the commit is written to. */
  target: string;
}

/** Says which repository a workflow change reaches and whether it is live at once. */
export function WorkflowHeadline({ repository, target }: WorkflowHeadlineProps) {
  return (
    <h1 className="text-lg leading-snug break-words">
      Changes what GitHub runs in{' '}
      <span className="font-bold">
        <PlainText text={repository} />
      </span>
      {target.startsWith(BRANCH_PREFIX) ? ', on branch ' : ', directly on '}
      <span className="font-bold">
        <PlainText text={target} />
      </span>
      {target.startsWith(BRANCH_PREFIX) ? '; it goes live only with a merge.' : '.'}
    </h1>
  );
}
