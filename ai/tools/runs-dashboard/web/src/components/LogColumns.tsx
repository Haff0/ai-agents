import type { RunState } from '../api/types';

export function LogColumns({ run, liveLogs }: { run: RunState | null; liveLogs: string[] }) {
    const agents =
        run?.activeAgents ??
        liveLogs.map((liveLog) => ({ role: liveLog, target: liveLog, status: 'available', liveLog }));
    return (
        <section className="logs-panel panel">
            <div className="panel-heading">
                <strong>LIVE LOGS</strong>
                <span>{liveLogs.length} log files</span>
            </div>
            <div className="log-columns">
                {agents.map((agent, index) => (
                    <article className="log-card" key={`${agent.role}-${index}`}>
                        <header>
                            <strong>{agent.role}</strong>
                            <span>{agent.status}</span>
                        </header>
                        <div className="log-content">
                            {agent.liveLog || liveLogs[index] || 'Waiting for log output…'}
                        </div>
                    </article>
                ))}
                {!agents.length && !liveLogs.length && (
                    <div className="placeholder">Log columns will appear when agents start.</div>
                )}
            </div>
        </section>
    );
}
