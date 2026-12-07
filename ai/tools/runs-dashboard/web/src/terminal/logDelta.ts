export interface LogDelta {
    reset: boolean;
    text: string;
}
export function getLogDelta(previous: string, next: string): LogDelta {
    if (next.length < previous.length || !next.startsWith(previous)) return { reset: true, text: next };
    return { reset: false, text: next.slice(previous.length) };
}

export interface LiveChunkResponse {
    content: string;
    nextOffset?: number;
    reset?: boolean;
}
export interface ResolvedLiveChunk {
    reset: boolean;
    text: string;
    nextOffset?: number;
    /** Full text to remember for the legacy content-diff path; empty once offsets are in use. */
    snapshot: string;
}

function resolveLegacyChunk(
    prevContent: string,
    prevOffset: number | undefined,
    response: LiveChunkResponse,
): ResolvedLiveChunk {
    // A server that stops sending offsets mid-session cannot be diffed against old content.
    if (prevOffset !== undefined)
        return { reset: true, text: response.content, nextOffset: undefined, snapshot: response.content };
    const delta = getLogDelta(prevContent, response.content);
    return { reset: delta.reset, text: delta.text, nextOffset: undefined, snapshot: response.content };
}

/**
 * With a byte offset, `content` is already the appended chunk, so it is written as-is.
 * Without one (legacy server), the content is diffed against what was written before.
 */
export function resolveLiveChunk(
    prevContent: string,
    prevOffset: number | undefined,
    response: LiveChunkResponse,
): ResolvedLiveChunk {
    if (typeof response.nextOffset !== 'number') return resolveLegacyChunk(prevContent, prevOffset, response);
    if (typeof prevOffset === 'number' && !response.reset)
        return { reset: false, text: response.content, nextOffset: response.nextOffset, snapshot: '' };
    return {
        reset: prevOffset !== undefined || !!response.reset,
        text: response.content,
        nextOffset: response.nextOffset,
        snapshot: response.content,
    };
}
