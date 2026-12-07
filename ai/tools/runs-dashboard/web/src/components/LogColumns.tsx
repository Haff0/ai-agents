import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { Terminal } from '@xterm/xterm';
import { FitAddon } from '@xterm/addon-fit';
import { api } from '../api/client';
import type { RunState } from '../api/types';
import { resolveLiveChunk } from '../terminal/logDelta';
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
    resyncKey,
}: {
    runId: string | null;
    column: LogColumn;
    refreshKey: number;
    resyncKey: number;
}) {
    const mount = useRef<HTMLDivElement>(null);
    const written = useRef('');
    const offsetRef = useRef<number | undefined>(undefined);
    const terminal = useRef<Terminal | null>(null);
    const [error, setError] = useState('');
    const clearLog = useCallback(() => {
        written.current = '';
        offsetRef.current = undefined;
        terminal.current?.reset();
    }, []);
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
    useEffect(() => clearLog(), [clearLog, runId, column.file]);
    useEffect(() => {
        if (resyncKey > 0) clearLog();
    }, [clearLog, resyncKey]);
    useEffect(() => {
        if (!runId || !terminal.current) return;
        let cancelled = false;
        // A superseded request is cancelled, so the next one still starts from the same offset.
        void api
            .live(runId, column.file, { offset: offsetRef.current })
            .then((result) => {
                if (cancelled) return;
                const instance = terminal.current;
                if (!instance) return;
                const atBottom = instance.buffer.active.viewportY >= instance.buffer.active.baseY;
                const chunk = resolveLiveChunk(written.current, offsetRef.current, result);
                if (chunk.reset) instance.reset();
                written.current = chunk.snapshot;
                offsetRef.current = chunk.nextOffset;
                if (chunk.text)
                    instance.write(chunk.text, () => {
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
    streamKind,
    streamVersion,
}: {
    run: RunState | null;
    liveLogs: string[];
    streamFile?: string;
    streamRunId?: string;
    streamKind?: string;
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
    // A resync has no run or file of its own, so every column reloads from its cursor reset.
    const isResync = streamKind === 'resync';
    return (
        <section className="logs-panel panel">
            <div className="panel-heading">
                <strong>LIVE LOGS</strong>
                <span>{columns.length} log files</span>
            </div>
            <div className="log-columns">
                {columns.map((column) => {
                    const isStreamed = streamRunId === run?.runId && streamFile === column.file;
                    return (
                        <LogTerminal
                            key={`${run?.runId}:${column.file}`}
                            runId={run?.runId ?? null}
                            column={column}
                            refreshKey={isResync || isStreamed ? streamVersion : 0}
                            resyncKey={isResync ? streamVersion : 0}
                        />
                    );
                })}
                {!columns.length && (
                    <div className="placeholder">Log columns will appear when agents start.</div>
                )}
            </div>
        </section>
    );
}
