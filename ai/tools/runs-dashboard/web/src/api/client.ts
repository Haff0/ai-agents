import type {
    Collection,
    ContentResponse,
    DiffFileResponse,
    DiffResponse,
    RunActivity,
    RunEvent,
    RunState,
    RunsResponse,
} from './types';

export class SessionExpiredError extends Error {
    constructor() {
        super('Session expired');
    }
}

async function request<T>(path: string): Promise<T> {
    const response = await fetch(path, { credentials: 'same-origin' });
    if (response.status === 401) throw new SessionExpiredError();
    if (!response.ok) throw new Error(`Request failed (${response.status})`);
    // API JSON is validated by the server contract; this is the typed JSON boundary.
    return (await response.json()) as T;
}

type QueryValue = string | number | undefined;

/** Appends only the defined params, so callers can pass optional cursors straight through. */
function withQuery(path: string, params: Record<string, QueryValue>): string {
    const pairs = Object.entries(params)
        .filter((entry): entry is [string, string | number] => entry[1] !== undefined)
        .map(([key, value]) => `${key}=${encodeURIComponent(String(value))}`);
    return pairs.length ? `${path}?${pairs.join('&')}` : path;
}

const runPath = (id: string) => `/api/runs/${encodeURIComponent(id)}`;

export async function createSession(token: string): Promise<void> {
    const response = await fetch('/api/session', {
        method: 'POST',
        headers: { Authorization: `Bearer ${token}` },
        credentials: 'same-origin',
    });
    if (!response.ok)
        throw new Error(
            response.status === 401
                ? 'Session could not be created'
                : `Session request failed (${response.status})`,
        );
}

export const api = {
    runs: () => request<RunsResponse>('/api/runs'),
    run: (id: string) =>
        request<{ ok: boolean; runId: string; state: RunState; liveLogs: string[]; hasPlan: boolean }>(
            runPath(id),
        ),
    events: (id: string, opts?: { limit?: number; afterOffset?: number }) =>
        request<Collection<RunEvent>>(
            withQuery(`${runPath(id)}/events`, {
                limit: opts?.limit ?? 250,
                afterOffset: opts?.afterOffset,
            }),
        ),
    activity: (id: string, opts?: { limit?: number; before?: string; afterOffset?: number }) =>
        request<Collection<RunActivity>>(
            withQuery(`${runPath(id)}/activity`, {
                limit: opts?.limit ?? 1000,
                before: opts?.before,
                afterOffset: opts?.afterOffset,
            }),
        ),
    plan: (id: string) => request<ContentResponse>(`${runPath(id)}/plan`),
    live: (id: string, file: string, opts?: { tailChars?: number; offset?: number }) =>
        request<ContentResponse>(
            withQuery(`${runPath(id)}/live/${encodeURIComponent(file)}`, {
                tailChars: opts?.tailChars ?? 60000,
                offset: opts?.offset,
            }),
        ),
    diff: (id: string) => request<DiffResponse>(`${runPath(id)}/diff`),
    diffFile: (id: string, path: string) =>
        request<DiffFileResponse>(
            `${runPath(id)}/diff/file?path=${encodeURIComponent(path)}`,
        ),
};
