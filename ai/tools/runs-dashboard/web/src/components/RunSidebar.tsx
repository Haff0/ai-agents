import type { RunSummary } from '../api/types';

interface Props {
    runs: RunSummary[];
    selectedId: string | null;
    onSelect: (id: string) => void;
}
function relativeTime(value: string): string {
    const minutes = Math.max(0, Math.floor((Date.now() - new Date(value).getTime()) / 60000));
    if (minutes < 1) return 'just now';
    if (minutes < 60) return `${minutes}m ago`;
    const hours = Math.floor(minutes / 60);
    return hours < 24 ? `${hours}h ago` : `${Math.floor(hours / 24)}d ago`;
}

export function RunSidebar({ runs, selectedId, onSelect }: Props) {
    return (
        <aside className="sidebar">
            <header className="sidebar-heading">
                <strong>RUNS</strong>
                <span>{runs.length}</span>
            </header>
            <nav className="run-list">
                {runs.map(({ runId, state }) => (
                    <button
                        key={runId}
                        className={`run-item ${selectedId === runId ? 'selected' : ''}`}
                        onClick={() => onSelect(runId)}
                    >
                        <span className="run-title">
                            {state.key || runId}
                            {state.needsDecision?.required && (
                                <i className="decision-dot" title="Needs decision" />
                            )}
                        </span>
                        <span className="run-meta">
                            <i className={`status-dot ${state.status}`} />
                            {state.status}
                            <span>{relativeTime(state.updatedAt)}</span>
                        </span>
                        <span className="run-step">
                            {state.step || state.lastActivity?.tool || 'No current step'}
                        </span>
                    </button>
                ))}
                {!runs.length && <p className="empty-list">No runs found.</p>}
            </nav>
        </aside>
    );
}
