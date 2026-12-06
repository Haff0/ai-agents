import type { RunActivity, RunEvent } from '../api/types';

export type GraphKind = 'model' | RunActivity['category'];
export interface GraphNode extends Record<string, unknown> {
    id: string;
    lane: string;
    kind: GraphKind;
    label: string;
    ts: string;
    endTs: string;
    count: number;
    targets: string[];
    omittedTargets: number;
    latest: boolean;
}
export interface GraphEdge {
    id: string;
    source: string;
    target: string;
}
export interface GraphOptions {
    hiddenCategories: Set<string>;
    until?: string;
}
export interface GraphResult {
    lanes: string[];
    nodes: GraphNode[];
    edges: GraphEdge[];
}

const laneRank = (lane: string) =>
    lane === 'planner' || lane.startsWith('planner-')
        ? 0
        : lane.startsWith('helper')
          ? 1
          : lane === 'executor'
            ? 2
            : lane === 'verify'
              ? 3
              : 4;
const laneOf = (role: string | null | undefined, ai: string | null | undefined) => role || ai || 'run';

export function buildGraph(events: RunEvent[], activity: RunActivity[], options: GraphOptions): GraphResult {
    const limit = options.until ? Date.parse(options.until) : Infinity;
    const records = [
        ...events
            .filter((e) => e.status === 'started' && Date.parse(e.ts) <= limit)
            .map((e) => ({ ts: e.ts, lane: laneOf(e.agentRole, e.agent), type: 'model' as const, event: e })),
        ...activity
            .filter((a) => Date.parse(a.ts) <= limit && !options.hiddenCategories.has(a.category))
            .map((a) => ({ ts: a.ts, lane: laneOf(a.agentRole, a.ai), type: a.category, item: a })),
    ].sort((a, b) => Date.parse(a.ts) - Date.parse(b.ts));
    const laneFirst = new Map<string, number>();
    records.forEach((r, i) => {
        if (!laneFirst.has(r.lane)) laneFirst.set(r.lane, i);
    });
    const lanes = [...laneFirst.keys()].sort(
        (a, b) => laneRank(a) - laneRank(b) || laneFirst.get(a)! - laneFirst.get(b)!,
    );
    const nodes: GraphNode[] = [];
    const latestModel = new Map<string, string>();
    let group: GraphNode | undefined;
    for (const record of records) {
        if (record.type === 'model') {
            const event = record.event;
            group = undefined;
            const node = makeNode(
                record.lane,
                'model',
                `${event.agent ?? record.lane} · ${event.model ?? event.phase}`,
                record.ts,
                event.agent ?? record.lane,
            );
            nodes.push(node);
            latestModel.set(record.lane, node.id);
            continue;
        }
        const item = record.item;
        const modelId = latestModel.get(record.lane);
        if (modelId && nodes[nodes.length - 1]?.id !== modelId && group?.lane !== record.lane)
            group = undefined;
        if (group?.lane === record.lane && group.kind === record.type) {
            group.endTs = item.ts;
            group.count++;
            addTarget(group, item.target);
            continue;
        }
        group = makeNode(record.lane, record.type, `${record.type}`, item.ts, item.target);
        if (modelId) group.id = `${modelId}:${group.id}`;
        nodes.push(group);
    }
    const ordered = [...nodes].sort((a, b) => Date.parse(a.ts) - Date.parse(b.ts));
    const laneLast = new Map<string, GraphNode>();
    const edges: GraphEdge[] = [];
    for (const node of ordered) {
        const previous = laneLast.get(node.lane);
        if (previous) edges.push({ id: `${previous.id}->${node.id}`, source: previous.id, target: node.id });
        else {
            const prior = ordered.filter((n) => n !== node && Date.parse(n.ts) < Date.parse(node.ts)).at(-1);
            if (prior) edges.push({ id: `${prior.id}->${node.id}`, source: prior.id, target: node.id });
        }
        laneLast.set(node.lane, node);
    }
    if (ordered.length) ordered[ordered.length - 1].latest = true;
    return { lanes, nodes: ordered, edges };
}

function makeNode(lane: string, kind: GraphKind, label: string, ts: string, target: string): GraphNode {
    const id = `${lane}:${kind}:${ts}`;
    return {
        id,
        lane,
        kind,
        label,
        ts,
        endTs: ts,
        count: 1,
        targets: target ? [target] : [],
        omittedTargets: 0,
        latest: false,
    };
}
function addTarget(node: GraphNode, target: string) {
    if (!target || node.targets.includes(target)) return;
    if (node.targets.length < 50) node.targets.push(target);
    else node.omittedTargets++;
}
