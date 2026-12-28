import { render, screen } from '@testing-library/react';
import { ReactFlowProvider, type NodeProps } from '@xyflow/react';
import { describe, expect, it } from 'vitest';
import { NodeCardRenderer, type WorkspaceNode } from './NodeCardRenderer';

function renderCard(type: string, status: string) {
  const props: NodeProps<WorkspaceNode> = {
    id: '1',
    type: 'workspace',
    data: { id: 1, type, name: 'Card', status, x: 0, y: 0, onPeek: () => {} },
    selected: false,
    dragging: false,
    draggable: true,
    selectable: true,
    deletable: false,
    isConnectable: true,
    zIndex: 0,
    positionAbsoluteX: 0,
    positionAbsoluteY: 0,
  };
  render(
    <ReactFlowProvider>
      <NodeCardRenderer {...props} />
    </ReactFlowProvider>,
  );
}

describe('NodeCardRenderer colours', () => {
  it.each([
    ['open', 'text-blue-700', 'dark:text-blue-400'],
    ['in-progress', 'text-amber-700', 'dark:text-amber-400'],
    ['closed', 'text-green-700', 'dark:text-green-400'],
  ])('shows status %s in the readable light shade and the unchanged dark one', (status, light, dark) => {
    renderCard('unknown', status);

    expect(screen.getByText(status)).toHaveClass(light, dark);
  });

  it.each([
    ['task', 'blue'],
    ['bug', 'red'],
    ['project', 'purple'],
    ['documentation', 'amber'],
    ['person', 'green'],
    ['organization', 'teal'],
  ])('shows the %s chip in the readable light shade and the unchanged dark one', (type, colour) => {
    renderCard(type, 'new');

    expect(screen.getByText(type)).toHaveClass(`text-${colour}-800`, `dark:text-${colour}-400`);
  });
});
