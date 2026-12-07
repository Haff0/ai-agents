import { useState, type CSSProperties } from 'react';
import type { RunSummary } from '../api/types';

interface Props {
    runs: RunSummary[];
    selectedId: string | null;
    onSelect: (id: string) => void;
}

interface RunItemProps {
    run: RunSummary;
    selectedId: string | null;
    onSelect: (id: string) => void;
}

const sessionToggleStyle: CSSProperties = {
    width: '100%',
    textAlign: 'left',
    background: 'none',
    border: 0,
    color: 'inherit',
    cursor: 'pointer',
    padding: '6px 8px',
};

function isSessionRun(runId: string): boolean {
    return runId.startsWith('_session');
}

function relativeTime(value: string): string {
    const minutes = Math.max(0, Math.floor((Date.now() - new Date(value).getTime()) / 60000));
    if (minutes < 1) return 'just now';
    if (minutes < 60) return `${minutes}m ago`;
    const hours = Math.floor(minutes / 60);
    return hours < 24 ? `${hours}h ago` : `${Math.floor(hours / 24)}d ago`;
}

function RunItem({ run: { runId, state }, selectedId, onSelect }: RunItemProps) {
    return (
        <button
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
    );
}

export function RunSidebar({ runs, selectedId, onSelect }: Props) {
    // null means "not toggled by the user yet": the default follows the auto-open rule below.
    const [sessionsOpen, setSessionsOpen] = useState<boolean | null>(null);
    const taskRuns = runs.filter(({ runId }) => !isSessionRun(runId));
    const sessions = runs.filter(({ runId }) => isSessionRun(runId));
    const selectedIsSession = selectedId !== null && isSessionRun(selectedId);
    const isOpen = sessionsOpen ?? (taskRuns.length === 0 || selectedIsSession);

    return (
        <aside className="sidebar">
            <header className="sidebar-heading">
                <strong>RUNS</strong>
                <span>{runs.length}</span>
            </header>
            <nav className="run-list">
                {taskRuns.map((run) => (
                    <RunItem key={run.runId} run={run} selectedId={selectedId} onSelect={onSelect} />
                ))}
                {!runs.length && <p className="empty-list">No runs found.</p>}
                {sessions.length > 0 && (
                    <>
                        <button
                            type="button"
                            className="session-toggle"
                            aria-expanded={isOpen}
                            style={sessionToggleStyle}
                            onClick={() => setSessionsOpen(!isOpen)}
                        >
                            {isOpen ? '-' : '+'} SESSIONS ({sessions.length})
                        </button>
                        {isOpen &&
                            sessions.map((run) => (
                                <RunItem key={run.runId} run={run} selectedId={selectedId} onSelect={onSelect} />
                            ))}
                    </>
                )}
            </nav>
        </aside>
    );
}
