export function TerminalBar({ runId, worktree }: { runId: string | null; worktree: string | null }) {
    return (
        <section className="terminal-bar">
            <header>
                <strong>TERMINAL</strong>
                <span>{worktree || 'No worktree reported'}</span>
            </header>
            <div className="terminal-content">
                {runId ? `PowerShell session placeholder · ${runId}` : 'Select a run to view its terminal.'}
            </div>
        </section>
    );
}
