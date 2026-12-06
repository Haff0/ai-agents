export interface LogDelta {
    reset: boolean;
    text: string;
}
export function getLogDelta(previous: string, next: string): LogDelta {
    if (next.length < previous.length || !next.startsWith(previous)) return { reset: true, text: next };
    return { reset: false, text: next.slice(previous.length) };
}
