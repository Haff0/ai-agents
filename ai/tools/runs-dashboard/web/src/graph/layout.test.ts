import { describe, expect, it } from 'vitest';
import type { RunActivity } from '../api/types';
import { buildGraph } from './buildGraph';
import { layoutGraph } from './layout';

describe('layoutGraph', () => {
    it('keeps nodes separate and lanes in supplied order', () => {
        const activity: RunActivity[] = ['planner', 'executor', 'verify'].map((agentRole, index) => ({
            ts: new Date(Date.UTC(2026, 0, 1, 0, 0, index)).toISOString(),
            ai: 'claude',
            agentRole,
            category: 'read',
            tool: 'Read',
            target: `file-${index}`,
        }));
        const graph = buildGraph([], activity, { hiddenCategories: new Set() });
        const result = layoutGraph(graph.nodes, graph.edges, graph.lanes);
        expect(result.nodes.map((node) => node.position.y)).toEqual([52, 152, 252]);
        for (let i = 0; i < result.nodes.length; i++)
            for (let j = i + 1; j < result.nodes.length; j++) {
                const a = result.nodes[i],
                    b = result.nodes[j];
                const overlaps =
                    a.position.x < b.position.x + 150 &&
                    a.position.x + 150 > b.position.x &&
                    a.position.y < b.position.y + 64 &&
                    a.position.y + 64 > b.position.y;
                expect(overlaps).toBe(false);
            }
    });
});
