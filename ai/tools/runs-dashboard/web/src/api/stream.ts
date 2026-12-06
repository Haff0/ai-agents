import { useEffect } from 'react';
import type { StreamChange } from './types';

export function useRunStream(onChange: (change: StreamChange) => void): void {
    useEffect(() => {
        let source: EventSource | null = null;
        let timer = 0;
        let stopped = false;
        const connect = () => {
            if (stopped) return;
            source = new EventSource('/api/stream', { withCredentials: true });
            source.addEventListener('change', (event) => {
                try {
                    onChange(JSON.parse((event as MessageEvent<string>).data) as StreamChange);
                } catch {
                    /* Ignore malformed stream data. */
                }
            });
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
    }, [onChange]);
}
