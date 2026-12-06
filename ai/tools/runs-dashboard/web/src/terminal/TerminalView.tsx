import { useEffect, useRef, useState } from 'react';
import { Terminal } from '@xterm/xterm';
import { FitAddon } from '@xterm/addon-fit';
import { encodePtyMessage, reconnectDelay } from './protocol';
import '@xterm/xterm/css/xterm.css';

export function TerminalView({ runId, onRestart }: { runId: string | null; onRestart: () => void }) {
    const mount = useRef<HTMLDivElement>(null);
    const terminal = useRef<Terminal | null>(null);
    const fit = useRef<FitAddon | null>(null);
    const [status, setStatus] = useState('disconnected');
    useEffect(() => {
        if (!mount.current) return;
        const instance = new Terminal({
            cursorBlink: true,
            fontFamily: 'Consolas, monospace',
            fontSize: 12,
            scrollback: 5000,
        });
        const addon = new FitAddon();
        instance.loadAddon(addon);
        instance.open(mount.current);
        addon.fit();
        terminal.current = instance;
        fit.current = addon;
        return () => {
            terminal.current = null;
            fit.current = null;
            instance.dispose();
        };
    }, []);
    useEffect(() => {
        const instance = terminal.current;
        if (!instance || !runId) {
            setStatus('disconnected');
            return;
        }
        let socket: WebSocket | null = null;
        let closed = false;
        let retry = 0;
        let timer = 0;
        let resizeTimer = 0;
        const endpoint = new URL(
            `/api/runs/${encodeURIComponent(runId)}/pty?cols=${instance.cols}&rows=${instance.rows}`,
            window.location.href,
        );
        endpoint.protocol = endpoint.protocol === 'https:' ? 'wss:' : 'ws:';
        const connect = () => {
            if (closed) return;
            setStatus('connecting');
            socket = new WebSocket(endpoint);
            socket.onopen = () => {
                retry = 0;
                setStatus('connected');
            };
            socket.onmessage = (event: MessageEvent<string>) => {
                if (typeof event.data === 'string') instance.write(event.data);
            };
            socket.onerror = () => setStatus('reconnecting');
            socket.onclose = () => {
                if (!closed) {
                    setStatus('reconnecting');
                    timer = window.setTimeout(connect, reconnectDelay(retry++));
                } else setStatus('disconnected');
            };
        };
        const send = (message: Parameters<typeof encodePtyMessage>[0]) => {
            if (socket?.readyState === WebSocket.OPEN) socket.send(encodePtyMessage(message));
        };
        const input = instance.onData((data) => send({ type: 'input', data }));
        const resize = instance.onResize(({ cols, rows }) => send({ type: 'resize', cols, rows }));
        const observer = new ResizeObserver(() => {
            window.clearTimeout(resizeTimer);
            resizeTimer = window.setTimeout(() => {
                fit.current?.fit();
                send({ type: 'resize', cols: instance.cols, rows: instance.rows });
            }, 120);
        });
        if (mount.current) observer.observe(mount.current);
        connect();
        return () => {
            closed = true;
            window.clearTimeout(timer);
            window.clearTimeout(resizeTimer);
            observer.disconnect();
            input.dispose();
            resize.dispose();
            socket?.close();
        };
    }, [runId]);
    return (
        <div className="terminal-emulator">
            <div className="terminal-toolbar">
                <span className={`terminal-status ${status}`} />
                {status}
                <button onClick={onRestart} disabled={!runId}>
                    Restart shell
                </button>
            </div>
            <div className="terminal-xterm" ref={mount} />
        </div>
    );
}
