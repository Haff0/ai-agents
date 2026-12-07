import { useEffect, useState } from 'react';
import type { RunState } from '../api/types';
import type { SelectedNodeDetail } from './GraphView';
import { DiffPanel } from '../panels/DiffPanel';
import { renderPlan } from '../panels/planHtml';
import { formatDuration } from '../graph/buildGraph';

type Tab = 'Plan' | 'Diff' | 'Detail';
function PlanPanel({ plan }: { plan: string }) {
    const [html, setHtml] = useState('');
    useEffect(() => {
        let active = true;
        void renderPlan(plan).then((result) => {
            if (active) setHtml(result);
        });
        return () => {
            active = false;
        };
    }, [plan]);
    if (!plan) return <p>No plan yet.</p>;
    return <div className="rendered-plan" dangerouslySetInnerHTML={{ __html: html }} />;
}
function StatusRows({ detail }: { detail: SelectedNodeDetail }) {
    return (
        <>
            <dt>Status</dt>
            <dd>{detail.status}</dd>
            {detail.verdict && (
                <>
                    <dt>Verdict</dt>
                    <dd>{detail.verdict}</dd>
                </>
            )}
            {detail.durationMs !== null && (
                <>
                    <dt>Duration</dt>
                    <dd>{formatDuration(detail.durationMs)}</dd>
                </>
            )}
            {detail.sources.length > 0 && (
                <>
                    <dt>Sources</dt>
                    <dd>{detail.sources.join(', ')}</dd>
                </>
            )}
        </>
    );
}
function DetailPanel({ detail }: { detail: SelectedNodeDetail | null }) {
    if (!detail) return <p>Select a graph node to see its details.</p>;
    const copy = (target: string) => void navigator.clipboard.writeText(target);
    return (
        <div className="node-detail">
            <h3>
                {detail.kind} · {detail.lane}
            </h3>
            <dl>
                <dt>Lane</dt>
                <dd>{detail.lane}</dd>
                <dt>Kind</dt>
                <dd>{detail.kind}</dd>
                <dt>Time range</dt>
                <dd>
                    {detail.ts}
                    {detail.endTs !== detail.ts ? ` – ${detail.endTs}` : ''}
                </dd>
                <dt>Count</dt>
                <dd>{detail.count}</dd>
                <StatusRows detail={detail} />
            </dl>
            <h4>Targets</h4>
            <ul>
                {detail.targets.map((target) => (
                    <li key={target}>
                        <span>{target}</span>
                        <button onClick={() => copy(target)}>Copy</button>
                    </li>
                ))}
            </ul>
            {detail.omittedTargets > 0 && <p>{detail.omittedTargets} additional targets omitted.</p>}
        </div>
    );
}

export function RightPanel({
    run,
    plan,
    detail,
    refreshKey,
}: {
    run: RunState | null;
    plan: string;
    detail: SelectedNodeDetail | null;
    refreshKey: number;
}) {
    const [tab, setTab] = useState<Tab>('Plan');
    useEffect(() => {
        if (detail) setTab('Detail');
    }, [detail]);
    useEffect(() => setTab('Plan'), [run?.runId]);
    return (
        <aside className="right-panel panel">
            <nav className="tabs">
                {(['Plan', 'Diff', 'Detail'] as Tab[]).map((name) => (
                    <button key={name} className={tab === name ? 'active' : ''} onClick={() => setTab(name)}>
                        {name}
                    </button>
                ))}
            </nav>
            <div className={`right-content ${tab === 'Diff' ? 'diff-content' : ''}`}>
                {tab === 'Plan' ? (
                    <PlanPanel plan={plan} />
                ) : tab === 'Diff' ? (
                    <DiffPanel runId={run?.runId ?? null} refreshKey={refreshKey} />
                ) : (
                    <DetailPanel detail={detail} />
                )}
            </div>
        </aside>
    );
}
