import { useState } from 'react';
import type { RunState } from '../api/types';

type Tab = 'Plan' | 'Diff' | 'Detail';
export function RightPanel({ run, plan }: { run: RunState | null; plan: string }) {
    const [tab, setTab] = useState<Tab>('Plan');
    const heading = plan
        .split('\n')
        .find((line) => /^#{1,6}\s/.test(line))
        ?.replace(/^#+\s*/, '');
    return (
        <aside className="right-panel panel">
            <nav className="tabs">
                {(['Plan', 'Diff', 'Detail'] as Tab[]).map((name) => (
                    <button key={name} className={tab === name ? 'active' : ''} onClick={() => setTab(name)}>
                        {name}
                    </button>
                ))}
            </nav>
            <div className="right-content">
                {tab === 'Plan' ? (
                    <>
                        <h3>{heading || 'Plan'}</h3>
                        <p>
                            {plan
                                ? `${plan.length.toLocaleString()} characters loaded`
                                : 'No plan content available.'}
                        </p>
                    </>
                ) : tab === 'Diff' ? (
                    <>
                        <h3>Diff</h3>
                        <p>Worktree: {run?.worktree || 'not reported'}</p>
                        <p>File diff details are ready for the next phase.</p>
                    </>
                ) : (
                    <>
                        <h3>Run details</h3>
                        <dl>
                            <dt>Run ID</dt>
                            <dd>{run?.runId || '—'}</dd>
                            <dt>Branch</dt>
                            <dd>{run?.branch || '—'}</dd>
                            <dt>Active agents</dt>
                            <dd>{run?.activeAgents?.map((agent) => agent.role).join(', ') || 'None'}</dd>
                            <dt>Summary</dt>
                            <dd>{run?.summary || '—'}</dd>
                        </dl>
                    </>
                )}
            </div>
        </aside>
    );
}
