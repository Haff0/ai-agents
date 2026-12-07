import type { RunActivity, RunEvent } from '../api/types';

export type GraphKind = 'model' | RunActivity['category'];
export type ActivityStatus = 'ok' | 'running' | 'error' | 'blocked';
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
    status: ActivityStatus;
    verdict: 'allowed' | 'blocked' | null;
    durationMs: number | null;
    errorCount: number;
    blockedCount: number;
    sources: string[];
}
export interface GraphEdge {
    id: string;
    source: string;
    target: string;
}
export interface GraphOptions {
    hiddenCategories: Set<string>;
    until?: string;
    onlyIssues?: boolean;
}
export interface GraphResult {
    lanes: string[];
    nodes: GraphNode[];
    edges: GraphEdge[];
}
/** One tool call: a start/end pair merged by callId, or a single record. */
export interface ResolvedActivity extends RunActivity {
    status: ActivityStatus;
    durationMs: number | null;
}

interface ModelRecord {
    kind: 'model';
    ts: string;
    lane: string;
    event: RunEvent;
}
interface ActivityRecord {
    kind: RunActivity['category'];
    ts: string;
    lane: string;
    item: ResolvedActivity;
}
type TimelineRecord = ModelRecord | ActivityRecord;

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

export function formatDuration(ms: number): string {
    return ms < 1000 ? `${ms}ms` : `${(ms / 1000).toFixed(1)}s`;
}

export function buildGraph(events: RunEvent[], activity: RunActivity[], options: GraphOptions): GraphResult {
    const limit = options.until ? Date.parse(options.until) : Infinity;
    const records = timelineRecords(events, activity, options, limit);
    const ordered = groupRecords(records).sort((a, b) => Date.parse(a.ts) - Date.parse(b.ts));
    if (ordered.length) ordered[ordered.length - 1].latest = true;
    return { lanes: orderLanes(records), nodes: ordered, edges: linkNodes(ordered) };
}

/** Pairs each start record with the end record sharing its callId; other records resolve on their own. */
export function resolveCalls(activity: RunActivity[]): ResolvedActivity[] {
    const endByCall = new Map<string, RunActivity>();
    for (const a of activity) {
        if (a.phase === 'end' && a.callId) endByCall.set(a.callId, a);
    }
    const startCalls = new Set(
        activity
            .filter((a) => a.phase === 'start')
            .map((a) => a.callId)
            .filter((id): id is string => !!id),
    );
    const resolved: ResolvedActivity[] = [];
    for (const a of activity) {
        if (a.phase === 'start') resolved.push(settleCall(a, a.callId ? endByCall.get(a.callId) : undefined));
        else if (!isPairedEnd(a, startCalls)) resolved.push(settleSingle(a));
    }
    return resolved;
}

function timelineRecords(
    events: RunEvent[],
    activity: RunActivity[],
    options: GraphOptions,
    limit: number,
): TimelineRecord[] {
    const modelRecords = events
        .filter((e) => e.status === 'started' && Date.parse(e.ts) <= limit)
        .map(
            (event): ModelRecord => ({ kind: 'model', ts: event.ts, lane: laneOf(event.agentRole, event.agent), event }),
        );
    const activityRecords = resolveCalls(activity.filter((a) => Date.parse(a.ts) <= limit))
        .filter((item) => !options.hiddenCategories.has(item.category))
        .map((item) => ({ kind: item.category, ts: item.ts, lane: laneOf(item.agentRole, item.ai), item }));
    const records: TimelineRecord[] = [...modelRecords, ...activityRecords].sort(
        (a, b) => Date.parse(a.ts) - Date.parse(b.ts),
    );
    return options.onlyIssues ? keepIssues(records) : records;
}

function orderLanes(records: TimelineRecord[]): string[] {
    const laneFirst = new Map<string, number>();
    records.forEach((record, index) => {
        if (!laneFirst.has(record.lane)) laneFirst.set(record.lane, index);
    });
    return [...laneFirst.keys()].sort(
        (a, b) => laneRank(a) - laneRank(b) || laneFirst.get(a)! - laneFirst.get(b)!,
    );
}

/** Keeps issue records, plus the model records that an issue in the same lane follows. */
function keepIssues(records: TimelineRecord[]): TimelineRecord[] {
    const issueAhead = new Set<string>();
    const kept = new Set<TimelineRecord>();
    for (const record of [...records].reverse()) {
        if (record.kind === 'model') {
            if (issueAhead.has(record.lane)) kept.add(record);
        } else if (isIssue(record.item)) {
            issueAhead.add(record.lane);
            kept.add(record);
        }
    }
    return records.filter((record) => kept.has(record));
}

function isIssue(item: ResolvedActivity): boolean {
    return item.status === 'error' || item.status === 'blocked' || item.verdict === 'blocked';
}

function groupRecords(records: TimelineRecord[]): GraphNode[] {
    const nodes: GraphNode[] = [];
    const latestModel = new Map<string, string>();
    let group: GraphNode | undefined;
    for (const record of records) {
        if (record.kind === 'model') {
            group = undefined;
            const node = modelNode(record);
            nodes.push(node);
            latestModel.set(record.lane, node.id);
        } else if (group && sameGroup(group, record)) {
            addItem(group, record.item);
        } else {
            group = activityNode(record, latestModel.get(record.lane));
            nodes.push(group);
        }
    }
    return nodes;
}

// Blocked and failed calls never join an ok group, so they stand out as their own node.
function sameGroup(group: GraphNode, record: ActivityRecord): boolean {
    return group.lane === record.lane && group.kind === record.kind && group.status === record.item.status;
}

function modelNode(record: ModelRecord): GraphNode {
    const { event, lane } = record;
    const agent = event.agent ?? lane;
    const node = makeNode(lane, 'model', `${agent} · ${event.model ?? event.phase}`, record.ts, 'ok');
    node.count = 1;
    addTarget(node, agent);
    return node;
}

function activityNode(record: ActivityRecord, modelId: string | undefined): GraphNode {
    const node = makeNode(record.lane, record.kind, record.kind, record.item.ts, record.item.status);
    if (modelId) node.id = `${modelId}:${node.id}`;
    addItem(node, record.item);
    return node;
}

function linkNodes(ordered: GraphNode[]): GraphEdge[] {
    const laneLast = new Map<string, GraphNode>();
    const edges: GraphEdge[] = [];
    for (const node of ordered) {
        const previous = laneLast.get(node.lane) ?? priorNode(ordered, node);
        if (previous) edges.push(edgeBetween(previous, node));
        laneLast.set(node.lane, node);
    }
    return edges;
}

function priorNode(ordered: GraphNode[], node: GraphNode): GraphNode | undefined {
    return ordered.filter((n) => n !== node && Date.parse(n.ts) < Date.parse(node.ts)).at(-1);
}

function edgeBetween(source: GraphNode, target: GraphNode): GraphEdge {
    return { id: `${source.id}->${target.id}`, source: source.id, target: target.id };
}

function settleCall(start: RunActivity, end: RunActivity | undefined): ResolvedActivity {
    return {
        ...start,
        status: end ? endedStatus(end) : openStatus(start),
        durationMs: elapsedMs(start, end),
        exitCode: end?.exitCode ?? start.exitCode ?? null,
        detail: nonEmpty(end?.detail) ?? start.detail ?? null,
        verdict: start.verdict ?? end?.verdict ?? null,
        source: start.source ?? end?.source ?? null,
    };
}

function settleSingle(activity: RunActivity): ResolvedActivity {
    return { ...activity, status: endedStatus(activity), durationMs: activity.durationMs ?? null };
}

function isPairedEnd(activity: RunActivity, startCalls: Set<string>): boolean {
    return activity.phase === 'end' && !!activity.callId && startCalls.has(activity.callId);
}

// Legacy records carry no status: a guard block counts as blocked, anything else as ok.
function endedStatus(activity: RunActivity): ActivityStatus {
    return activity.status ?? (activity.verdict === 'blocked' ? 'blocked' : 'ok');
}

// A start without an end is still running, unless the guard blocked it or it already failed.
function openStatus(start: RunActivity): ActivityStatus {
    if (start.verdict === 'blocked' || start.status === 'blocked') return 'blocked';
    if (start.status === 'error') return 'error';
    return 'running';
}

function elapsedMs(start: RunActivity, end: RunActivity | undefined): number | null {
    if (end?.durationMs != null) return end.durationMs;
    if (start.durationMs != null) return start.durationMs;
    if (!end) return null;
    const elapsed = Date.parse(end.ts) - Date.parse(start.ts);
    return Number.isFinite(elapsed) ? elapsed : null;
}

function nonEmpty(text: string | null | undefined): string | null {
    return text ? text : null;
}

function makeNode(
    lane: string,
    kind: GraphKind,
    label: string,
    ts: string,
    status: ActivityStatus,
): GraphNode {
    return {
        id: `${lane}:${kind}:${status}:${ts}`,
        lane,
        kind,
        label,
        ts,
        endTs: ts,
        count: 0,
        targets: [],
        omittedTargets: 0,
        latest: false,
        status,
        verdict: null,
        durationMs: null,
        errorCount: 0,
        blockedCount: 0,
        sources: [],
    };
}

function addItem(node: GraphNode, item: ResolvedActivity) {
    node.endTs = item.ts;
    node.count++;
    addTarget(node, item.target);
    node.verdict = mergeVerdict(node.verdict, item.verdict);
    node.durationMs = addDuration(node.durationMs, item.durationMs);
    if (item.status === 'error') node.errorCount++;
    if (item.status === 'blocked') node.blockedCount++;
    if (item.source && !node.sources.includes(item.source)) node.sources.push(item.source);
}

// A blocked verdict wins over allowed, so one blocked call marks the whole node.
function mergeVerdict(current: GraphNode['verdict'], next: RunActivity['verdict']): GraphNode['verdict'] {
    if (current === 'blocked' || next === 'blocked') return 'blocked';
    return next ?? current;
}

function addDuration(total: number | null, next: number | null): number | null {
    if (next == null) return total;
    return (total ?? 0) + next;
}

function addTarget(node: GraphNode, target: string) {
    if (!target || node.targets.includes(target)) return;
    if (node.targets.length < 50) node.targets.push(target);
    else node.omittedTargets++;
}
