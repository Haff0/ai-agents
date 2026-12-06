import type { RunState } from '../api/types';

export function TopBar({ run, runsRoot }: { run: RunState | null; runsRoot: string }) {
    const decision = run?.needsDecision;
    async function copyCommand() {
        if (decision?.actionCommand) await navigator.clipboard.writeText(decision.actionCommand);
    }
    return (
        <header className="top-area">
            <div className="topbar">
                <div>
                    <strong>{run?.key || run?.runId || 'Select a run'}</strong>
                    {run && <span className="muted"> · {run.runId}</span>}
                </div>
                {run && (
                    <>
                        <span className={`badge ${run.status}`}>{run.status}</span>
                        <span className="step-label">{run.step || 'No step'}</span>
                    </>
                )}
                <span className="runs-root" title={runsRoot}>
                    Runs: {runsRoot || '—'}
                </span>
            </div>
            {decision?.required && (
                <div className="decision-banner">
                    <span>
                        <strong>{decision.kind || 'Decision needed'}</strong>
                        {decision.summary && ` · ${decision.summary}`}
                    </span>
                    {decision.actionCommand && (
                        <button className="copy-button" onClick={() => void copyCommand()}>
                            Copy command
                        </button>
                    )}
                </div>
            )}
        </header>
    );
}
