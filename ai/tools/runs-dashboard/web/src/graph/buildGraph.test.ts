import { describe, expect, it } from 'vitest';
import type { RunActivity, RunEvent } from '../api/types';
import { buildGraph } from './buildGraph';

const at = (n: number) => new Date(Date.UTC(2026, 0, 1, 0, 0, n)).toISOString();
const item = (n: number, category: RunActivity['category'], role = 'planner'): RunActivity => ({
    ts: at(n),
    ai: 'claude',
    agentRole: role,
    category,
    tool: 'test',
    target: `file-${n}`,
});
const opts = { hiddenCategories: new Set<string>() };

describe('buildGraph', () => {
    it('groups 243 consecutive calls into the expected category nodes', () => {
        const activity = Array.from({ length: 243 }, (_, i) =>
            item(i, i < 100 ? 'read' : i < 200 ? 'search' : 'write'),
        );
        const graph = buildGraph([], activity, opts);
        expect(graph.nodes.map((node) => [node.kind, node.count])).toEqual([
            ['read', 100],
            ['search', 100],
            ['write', 43],
        ]);
        expect(graph.nodes[0].targets).toHaveLength(50);
        expect(graph.nodes[0].omittedTargets).toBe(50);
        expect(graph.nodes.at(-1)?.latest).toBe(true);
    });

    it('orders planner, executor, verify lanes and connects their starts', () => {
        const events: RunEvent[] = [
            {
                ts: at(1),
                phase: 'plan',
                status: 'started',
                agent: 'claude',
                agentRole: 'planner',
                model: 'opus',
            },
            {
                ts: at(3),
                phase: 'execute',
                status: 'started',
                agent: 'codex',
                agentRole: 'executor',
                model: 'gpt',
            },
            { ts: at(5), phase: 'verify', status: 'started', agent: 'verify-cmd', agentRole: 'verify' },
        ];
        const graph = buildGraph(events, [item(2, 'read'), item(4, 'write', 'executor')], opts);
        expect(graph.lanes).toEqual(['planner', 'executor', 'verify']);
        expect(graph.edges.some((edge) => edge.target.includes('executor:model'))).toBe(true);
    });

    it('filters categories and clips records at replay time', () => {
        const graph = buildGraph([], [item(1, 'read'), item(2, 'write'), item(3, 'shell')], {
            hiddenCategories: new Set(['write']),
            until: at(2),
        });
        expect(graph.nodes.map((node) => node.kind)).toEqual(['read']);
    });

    it('uses one ai lane for an interactive session', () => {
        const graph = buildGraph([], [{ ...item(1, 'read'), agentRole: null, ai: 'claude' }], opts);
        expect(graph.lanes).toEqual(['claude']);
    });
});
