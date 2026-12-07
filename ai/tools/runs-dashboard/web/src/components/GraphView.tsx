import { useEffect, useMemo, useState } from 'react';
import {
    Background,
    Controls,
    Handle,
    Position,
    ReactFlow,
    ReactFlowProvider,
    useReactFlow,
    type Node,
    type NodeProps,
} from '@xyflow/react';
import '@xyflow/react/dist/style.css';
import type { RunActivity, RunEvent, RunState } from '../api/types';
import { buildGraph, formatDuration, type ActivityStatus, type GraphNode } from '../graph/buildGraph';
import { layoutGraph } from '../graph/layout';

export type SelectedNodeDetail = Pick<
    GraphNode,
    | 'lane'
    | 'kind'
    | 'ts'
    | 'endTs'
    | 'count'
    | 'targets'
    | 'omittedTargets'
    | 'status'
    | 'verdict'
    | 'durationMs'
    | 'errorCount'
    | 'blockedCount'
    | 'sources'
>;
const categories = ['model', 'read', 'search', 'write', 'shell', 'invoke', 'tool'];
const icons: Record<string, string> = {
    model: '◈',
    read: '⌕',
    search: '⌕',
    write: '✎',
    shell: '>_',
    invoke: '↗',
    tool: '⚙',
};
const statusLabels: Record<ActivityStatus, string> = {
    ok: '',
    running: '◌ running',
    blocked: '⊘ blocked',
    error: '✕ error',
};

function NodeTags({ data }: { data: GraphNode }) {
    return (
        <>
            {data.status !== 'ok' && <span className={`node-tag ${data.status}`}>{statusLabels[data.status]}</span>}
            {data.durationMs !== null && <span className="node-tag duration">{formatDuration(data.durationMs)}</span>}
        </>
    );
}

function ActivityNode({ data }: NodeProps<Node<GraphNode>>) {
    return (
        <div
            className={`graph-node ${data.kind} status-${data.status} ${data.latest ? 'latest' : ''}`}
            title={`${data.label} · ${data.ts}`}
        >
            <Handle type="target" position={Position.Left} />
            <NodeTags data={data} />
            <strong>
                {icons[data.kind]} {data.kind} {data.count > 1 && `×${data.count}`}
            </strong>
            <span>
                {data.targets[0] ?? data.label}
                {data.omittedTargets > 0 && ` +${data.omittedTargets}`}
            </span>
            <Handle type="source" position={Position.Right} />
        </div>
    );
}

// Defined once at module level: React Flow re-mounts every node when nodeTypes changes identity.
const nodeTypes = { activity: ActivityNode };

function GraphCanvas({
    nodes,
    edges,
    lanes,
    runId,
    onSelectNode,
}: {
    nodes: ReturnType<typeof layoutGraph>['nodes'];
    edges: ReturnType<typeof layoutGraph>['edges'];
    lanes: string[];
    runId: string;
    onSelectNode?: (detail: SelectedNodeDetail) => void;
}) {
    const flow = useReactFlow();
    const [userMoved, setUserMoved] = useState(false);
    useEffect(() => {
        setUserMoved(false);
        void flow.fitView({ padding: 0.15, duration: 200 });
    }, [runId, flow]);
    useEffect(() => {
        const latest = nodes.find((node) => node.data.latest);
        if (latest && !userMoved)
            void flow.setCenter(latest.position.x + 75, latest.position.y + 32, { duration: 200, zoom: 1 });
    }, [nodes, userMoved, flow]);
    return (
        <div className="graph-canvas">
            <div className="graph-lane-labels">
                {lanes.map((lane) => (
                    <span key={lane}>{lane}</span>
                ))}
            </div>
            <ReactFlow<Node<GraphNode>>
                nodes={nodes}
                edges={edges}
                nodeTypes={nodeTypes}
                fitView
                onMoveStart={() => setUserMoved(true)}
                onNodeClick={(_, node) => {
                    // Stop following the newest node, or the view jumps away from what the user selected.
                    setUserMoved(true);
                    onSelectNode?.(node.data);
                }}
                proOptions={{ hideAttribution: true }}
            >
                <Background color="#303746" gap={22} />
                <Controls position="bottom-right" />
            </ReactFlow>
        </div>
    );
}

interface ToolbarProps {
    hidden: string[];
    onToggleCategory: (category: string) => void;
    issuesOnly: boolean;
    onToggleIssues: () => void;
    slider: number;
    onSlider: (value: number) => void;
}

function GraphToolbar({ hidden, onToggleCategory, issuesOnly, onToggleIssues, slider, onSlider }: ToolbarProps) {
    return (
        <div className="graph-toolbar">
            {categories.map((category) => (
                <button
                    key={category}
                    className={hidden.includes(category) ? '' : 'active'}
                    onClick={() => onToggleCategory(category)}
                >
                    {category}
                </button>
            ))}
            <button className={`issues-toggle ${issuesOnly ? 'active' : ''}`} onClick={onToggleIssues}>
                Issues only
            </button>
            <label>
                Replay{' '}
                <input
                    type="range"
                    min="0"
                    max="1000"
                    value={slider}
                    onChange={(event) => onSlider(Number(event.target.value))}
                />
            </label>
            <button onClick={() => onSlider(1000)}>Live</button>
        </div>
    );
}

// Replay cut-off between the first and last node; undefined means live (no clipping).
function replayCutoff(nodes: GraphNode[], slider: number): string | undefined {
    const start = nodes[0]?.ts;
    const end = nodes.at(-1)?.endTs;
    if (slider >= 1000 || !start || !end) return undefined;
    const span = Date.parse(end) - Date.parse(start);
    return new Date(Date.parse(start) + (span * slider) / 1000).toISOString();
}

export function GraphView({
    run,
    activity,
    events,
    onSelectNode,
}: {
    run: RunState | null;
    activity: RunActivity[];
    events: RunEvent[];
    onSelectNode?: (detail: SelectedNodeDetail) => void;
}) {
    const [hidden, setHidden] = useState<string[]>([]);
    const [slider, setSlider] = useState(1000);
    const [issuesOnly, setIssuesOnly] = useState(false);
    const full = useMemo(
        () => buildGraph(events, activity, { hiddenCategories: new Set() }),
        [events, activity],
    );
    const until = replayCutoff(full.nodes, slider);
    const graph = useMemo(
        () => buildGraph(events, activity, { hiddenCategories: new Set(hidden), until, onlyIssues: issuesOnly }),
        [events, activity, hidden, until, issuesOnly],
    );
    const positioned = useMemo(() => layoutGraph(graph.nodes, graph.edges, graph.lanes), [graph]);
    const toggle = (category: string) =>
        setHidden((current) =>
            current.includes(category) ? current.filter((item) => item !== category) : [...current, category],
        );
    const emptyMessage = issuesOnly && full.nodes.length ? 'No issues in this run' : 'Waiting for run activity';
    return (
        <section className="graph-panel panel">
            <div className="panel-heading">
                <strong>ACTIVITY GRAPH</strong>
                <span>
                    {activity.length} activity · {events.length} events
                </span>
            </div>
            <GraphToolbar
                hidden={hidden}
                onToggleCategory={toggle}
                issuesOnly={issuesOnly}
                onToggleIssues={() => setIssuesOnly((current) => !current)}
                slider={slider}
                onSlider={setSlider}
            />
            {!graph.nodes.length ? (
                <div className="placeholder">{emptyMessage}</div>
            ) : (
                // useReactFlow in GraphCanvas needs a provider above it.
                <ReactFlowProvider key={run?.runId ?? 'none'}>
                    <GraphCanvas
                        nodes={positioned.nodes}
                        edges={positioned.edges}
                        lanes={graph.lanes}
                        runId={run?.runId ?? ''}
                        onSelectNode={onSelectNode}
                    />
                </ReactFlowProvider>
            )}
        </section>
    );
}
