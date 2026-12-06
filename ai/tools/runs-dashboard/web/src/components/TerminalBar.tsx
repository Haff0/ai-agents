import { useState } from 'react';
import { TerminalView } from '../terminal/TerminalView';

export function TerminalBar({ runId, worktree }: { runId: string | null; worktree: string | null }) {
    const [restartKey, setRestartKey] = useState(0);
    async function restart() {
        if (!runId) return;
        await fetch(`/api/runs/${encodeURIComponent(runId)}/pty`, {
            method: 'DELETE',
            credentials: 'same-origin',
        });
        setRestartKey((value) => value + 1);
    }
    return (
        <section className="terminal-bar">
            <header>
                <strong>TERMINAL</strong>
                <span title={worktree ?? ''}>CWD: {worktree || 'workspace root'}</span>
            </header>
            <div className="terminal-warning">
                Real PowerShell: commands run with your rights and bypass AI guards.
            </div>
            <TerminalView key={`${runId}:${restartKey}`} runId={runId} onRestart={() => void restart()} />
        </section>
    );
}
