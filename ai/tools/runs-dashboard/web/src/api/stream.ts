import { useEffect } from 'react';
import type { StreamChange } from './types';

const RESYNC_CHANGE: StreamChange = { runId: '', kind: 'resync' };

function parseChange(event: Event): StreamChange | null {
    try {
        return JSON.parse((event as MessageEvent<string>).data) as StreamChange;
    } catch {
        return null; // Malformed stream data is ignored.
    }
}

/** Subscribes to the reader's change stream once `enabled` (the session cookie exists). */
export function useRunStream(onChange: (change: StreamChange) => void, enabled: boolean): void {
    useEffect(() => {
        if (!enabled) return;
        let source: EventSource | null = null;
        let timer = 0;
        let stopped = false;
        const connect = () => {
            if (stopped) return;
            source = new EventSource('/api/stream', { withCredentials: true });
            source.addEventListener('change', (event) => {
                const change = parseChange(event);
                if (change) onChange(change);
            });
            // The reader asks for a full reload when its offsets can no longer be trusted.
            source.addEventListener('resync', () => onChange(RESYNC_CHANGE));
            source.onerror = () => {
                source?.close();
                timer = window.setTimeout(connect, 1500);
            };
        };
        connect();
        return () => {
            stopped = true;
            source?.close();
            window.clearTimeout(timer);
        };
    }, [onChange, enabled]);
}
