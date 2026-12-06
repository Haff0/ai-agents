import { useEffect, useMemo, useRef, useState } from 'react';
import { Terminal } from '@xterm/xterm';
import { FitAddon } from '@xterm/addon-fit';
import { api } from '../api/client';
import type { RunState } from '../api/types';
import { getLogDelta } from '../terminal/logDelta';
import '@xterm/xterm/css/xterm.css';

interface LogColumn {
    file: string;
    role: string;
    target: string;
    model: string;
    status: string;
}
function LogTerminal({
    runId,
    column,
    refreshKey,
}: {
    runId: string | null;
    column: LogColumn;
    refreshKey: number;
}) {
    const mount = useRef<HTMLDivElement>(null);
    const written = useRef('');
    const terminal = useRef<Terminal | null>(null);
    const [error, setError] = useState('');
    useEffect(() => {
        if (!mount.current) return;
        const instance = new Terminal({
            disableStdin: true,
            convertEol: true,
            fontFamily: 'Consolas, monospace',
            fontSize: 11,
            scrollback: 5000,
        });
        const fit = new FitAddon();
        instance.loadAddon(fit);
        instance.open(mount.current);
        fit.fit();
        terminal.current = instance;
        const observer = new ResizeObserver(() => fit.fit());
        observer.observe(mount.current);
        return () => {
            observer.disconnect();
            terminal.current = null;
            instance.dispose();
        };
    }, []);
    useEffect(() => {
        if (!runId || !terminal.current) return;
        let cancelled = false;
        void api
            .live(runId, column.file)
            .then((result) => {
                if (cancelled) return;
                const instance = terminal.current;
                if (!instance) return;
                const atBottom = instance.buffer.active.viewportY >= instance.buffer.active.baseY;
                const delta = getLogDelta(written.current, result.content);
                if (delta.reset) instance.reset();
                written.current = result.content;
                if (delta.text)
                    instance.write(delta.text, () => {
                        if (atBottom) instance.scrollToBottom();
                    });
                setError('');
            })
            .catch((reason: unknown) =>
                setError(reason instanceof Error ? reason.message : 'Log unavailable'),
            );
        return () => {
            cancelled = true;
        };
    }, [runId, column.file, refreshKey]);
    useEffect(() => {
        written.current = '';
        terminal.current?.reset();
    }, [runId, column.file]);
    return (
        <article className="log-card">
            <header>
                <strong>{column.role}</strong>
                <span>{column.status}</span>
                <small>
                    {column.target} · {column.model || 'model unknown'}
                </small>
            </header>
            {error && <div className="log-error">{error}</div>}
            <div className="log-terminal" ref={mount} />
        </article>
    );
}

export function LogColumns({
    run,
    liveLogs,
    streamFile,
    streamRunId,
    streamVersion,
}: {
    run: RunState | null;
    liveLogs: string[];
    streamFile?: string;
    streamRunId?: string;
    streamVersion: number;
}) {
    const columns = useMemo(() => {
        const agents = run?.activeAgents ?? [];
        const assigned = new Set(
            agents.map((agent) => agent.liveLog).filter((file): file is string => !!file),
        );
        const agentColumns = agents
            .filter((agent) => agent.liveLog)
            .map((agent) => ({
                file: agent.liveLog!,
                role: agent.role,
                target: agent.target,
                model: agent.model ?? '',
                status: agent.status,
            }));
        const extras = liveLogs
            .filter((file) => !assigned.has(file))
            .reverse()
            .map((file) => ({ file, role: file, target: file, model: '', status: 'available' }));
        return [...agentColumns, ...extras];
    }, [run?.activeAgents, liveLogs]);
    return (
        <section className="logs-panel panel">
            <div className="panel-heading">
                <strong>LIVE LOGS</strong>
                <span>{columns.length} log files</span>
            </div>
            <div className="log-columns">
                {columns.map((column) => (
                    <LogTerminal
                        key={`${run?.runId}:${column.file}`}
                        runId={run?.runId ?? null}
                        column={column}
                        refreshKey={
                            streamRunId === run?.runId && streamFile === column.file ? streamVersion : 0
                        }
                    />
                ))}
                {!columns.length && (
                    <div className="placeholder">Log columns will appear when agents start.</div>
                )}
            </div>
        </section>
    );
}
