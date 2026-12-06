import dagre from 'dagre';
import { Position, type Edge, type Node } from '@xyflow/react';
import type { GraphNode } from './buildGraph';

export type PositionedNode = Node<GraphNode>;
export function layoutGraph(
    nodes: GraphNode[],
    edges: { id: string; source: string; target: string }[],
    lanes: string[],
): { nodes: PositionedNode[]; edges: Edge[] } {
    const graph = new dagre.graphlib.Graph();
    graph.setGraph({ rankdir: 'LR', nodesep: 22, ranksep: 70, marginx: 30, marginy: 20 });
    graph.setDefaultEdgeLabel(() => ({}));
    const laneIndex = new Map(lanes.map((lane, index) => [lane, index]));
    const sorted = [...nodes].sort((a, b) => Date.parse(a.ts) - Date.parse(b.ts));
    sorted.forEach((node, index) => {
        graph.setNode(node.id, {
            width: 150,
            height: 64,
            rank: index,
            order: laneIndex.get(node.lane) ?? lanes.length,
        });
        if (index) graph.setEdge(sorted[index - 1].id, node.id, { weight: 0.1, minlen: 1 });
    });
    dagre.layout(graph);
    const laneY = new Map(lanes.map((lane, index) => [lane, 52 + index * 100]));
    return {
        nodes: nodes.map((node) => {
            const position = graph.node(node.id) as { x: number; y: number } | undefined;
            return {
                id: node.id,
                type: 'activity',
                data: node,
                position: { x: (position?.x ?? 75) + 45, y: laneY.get(node.lane) ?? 52 },
                sourcePosition: Position.Right,
                targetPosition: Position.Left,
            };
        }),
        edges: edges.map((edge) => ({ ...edge, type: 'smoothstep', animated: false })),
    };
}
