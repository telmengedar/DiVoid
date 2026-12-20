import type { ReactNode, Ref } from 'react';
import { useDroppable } from '@dnd-kit/core';
import type { NodeDetails } from '@/types/divoid';
import { TaskKanbanCard } from './TaskKanbanCard';

const STATUS_COLORS: Readonly<Record<string, string>> = {
  new: 'bg-amber-100 text-amber-800 dark:bg-amber-900/30 dark:text-amber-400',
  open: 'bg-emerald-100 text-emerald-800 dark:bg-emerald-900/30 dark:text-emerald-400',
  'in-progress': 'bg-blue-100 text-blue-800 dark:bg-blue-900/30 dark:text-blue-400',
  closed: 'bg-muted text-muted-foreground',
};

const NEUTRAL_COLOR = 'bg-muted text-muted-foreground';

interface ColumnFrameProps {
  testId: string;
  label: ReactNode;
  labelClassName: string;
  tasks: NodeDetails[];
  dropRef?: Ref<HTMLDivElement>;
  isOver: boolean;
  dropZoneTestId: string;
}

function ColumnFrame({
  testId,
  label,
  labelClassName,
  tasks,
  dropRef,
  isOver,
  dropZoneTestId,
}: ColumnFrameProps) {
  return (
    <div
      ref={dropRef}
      className="flex flex-col gap-2 min-w-[220px] flex-1"
      data-testid={testId}
      data-kanban-column="true"
    >
      <div className="flex items-center justify-between px-1">
        <span
          className={[
            'inline-flex items-center rounded-full px-2.5 py-0.5 text-xs font-medium',
            labelClassName,
          ].join(' ')}
        >
          {label}
        </span>
        <span className="text-xs text-muted-foreground tabular-nums">{tasks.length}</span>
      </div>
      <div
        data-testid={dropZoneTestId}
        className={[
          'flex flex-col gap-2 rounded-lg border border-dashed p-2 min-h-[120px] transition-colors',
          isOver ? 'border-primary/60 bg-primary/5' : 'border-border bg-muted/20',
        ].join(' ')}
      >
        {tasks.map((task) => (
          <TaskKanbanCard key={task.id} task={task} />
        ))}
      </div>
    </div>
  );
}

interface TaskKanbanColumnProps {
  /** Status this column shows; it is also the droppable id a drop reports. */
  status: string;
  /** Cards in the column, already sorted. */
  tasks: NodeDetails[];
}

/** Board column for one status; the whole column, header included, is a drop target. */
export function TaskKanbanColumn({ status, tasks }: TaskKanbanColumnProps) {
  const { setNodeRef, isOver } = useDroppable({ id: status });

  return (
    <ColumnFrame
      testId={`kanban-column-${status}`}
      label={status}
      labelClassName={`capitalize ${STATUS_COLORS[status] ?? NEUTRAL_COLOR}`}
      tasks={tasks}
      dropRef={setNodeRef}
      isOver={isOver}
      dropZoneTestId={`kanban-column-drop-${status}`}
    />
  );
}

/** Droppable id of the no-status column; empty, so it cannot equal a real status. */
export const NO_STATUS_DROP_ID = '';

interface NoStatusKanbanColumnProps {
  /** Tasks without a status, already sorted. */
  tasks: NodeDetails[];
}

/** Board column for tasks without a status; it takes drops only to reject them, so none can clear a status. */
export function NoStatusKanbanColumn({ tasks }: NoStatusKanbanColumnProps) {
  const { setNodeRef } = useDroppable({ id: NO_STATUS_DROP_ID });

  return (
    <ColumnFrame
      testId="kanban-no-status-column"
      label="no status"
      labelClassName={`italic ${NEUTRAL_COLOR}`}
      tasks={tasks}
      dropRef={setNodeRef}
      isOver={false}
      dropZoneTestId="kanban-no-status-column-cards"
    />
  );
}
