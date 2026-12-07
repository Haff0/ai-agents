import { describe, expect, it } from 'vitest';
import type { RunActivity, RunEvent } from '../api/types';
import { buildGraph, formatDuration } from './buildGraph';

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

    it('defaults legacy records to ok status with no duration', () => {
        const [node] = buildGraph([], [item(1, 'read')], opts).nodes;
        expect(node.status).toBe('ok');
        expect(node.durationMs).toBeNull();
        expect(node.sources).toEqual([]);
    });

    it('merges start and end records sharing a callId into one ok node', () => {
        const graph = buildGraph(
            [],
            [
                { ...item(1, 'shell'), callId: 'c1', phase: 'start', source: 'hook' },
                { ...item(2, 'shell'), callId: 'c1', phase: 'end', status: 'ok', durationMs: 420 },
            ],
            opts,
        );
        expect(graph.nodes).toHaveLength(1);
        expect(graph.nodes[0]).toMatchObject({ count: 1, ts: at(1), status: 'ok', durationMs: 420 });
        expect(graph.nodes[0].sources).toEqual(['hook']);
    });

    it('falls back to the timestamp gap when the end has no durationMs', () => {
        const graph = buildGraph(
            [],
            [
                { ...item(1, 'shell'), callId: 'c2', phase: 'start' },
                { ...item(3, 'shell'), callId: 'c2', phase: 'end', status: 'ok' },
            ],
            opts,
        );
        expect(graph.nodes[0].durationMs).toBe(2000);
    });

    it('marks a start without an end as running', () => {
        const [node] = buildGraph([], [{ ...item(1, 'shell'), callId: 'c3', phase: 'start' }], opts).nodes;
        expect(node.status).toBe('running');
        expect(node.durationMs).toBeNull();
    });

    it('keeps blocked and error calls as their own nodes instead of hiding them in an ok batch', () => {
        const graph = buildGraph(
            [],
            [
                item(1, 'read'),
                { ...item(2, 'read'), status: 'blocked', verdict: 'blocked' },
                item(3, 'read'),
                { ...item(4, 'shell'), status: 'error', exitCode: 1 },
            ],
            opts,
        );
        expect(graph.nodes.map((node) => [node.kind, node.status])).toEqual([
            ['read', 'ok'],
            ['read', 'blocked'],
            ['read', 'ok'],
            ['shell', 'error'],
        ]);
        expect(graph.nodes[1]).toMatchObject({ blockedCount: 1, verdict: 'blocked' });
        expect(graph.nodes[3].errorCount).toBe(1);
    });

    it('keeps only issue calls and the models preceding them when onlyIssues is set', () => {
        const events: RunEvent[] = [
            { ts: at(0), phase: 'plan', status: 'started', agent: 'claude', agentRole: 'planner', model: 'opus' },
        ];
        const graph = buildGraph(
            events,
            [item(1, 'read'), { ...item(2, 'shell'), status: 'error' }, item(3, 'read')],
            { ...opts, onlyIssues: true },
        );
        expect(graph.nodes.map((node) => node.kind)).toEqual(['model', 'shell']);
    });

    it('formats durations in milliseconds or seconds', () => {
        expect(formatDuration(420)).toBe('420ms');
        expect(formatDuration(1800)).toBe('1.8s');
    });
});
