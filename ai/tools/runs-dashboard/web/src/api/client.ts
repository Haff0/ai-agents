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
            `/api/runs/${encodeURIComponent(id)}`,
        ),
    events: (id: string) =>
        request<Collection<RunEvent>>(`/api/runs/${encodeURIComponent(id)}/events?limit=250`),
    activity: (id: string) =>
        request<Collection<RunActivity>>(`/api/runs/${encodeURIComponent(id)}/activity?limit=1000`),
    plan: (id: string) => request<ContentResponse>(`/api/runs/${encodeURIComponent(id)}/plan`),
    live: (id: string, file: string) =>
        request<ContentResponse>(
            `/api/runs/${encodeURIComponent(id)}/live/${encodeURIComponent(file)}?tailChars=60000`,
        ),
    diff: (id: string) => request<DiffResponse>(`/api/runs/${encodeURIComponent(id)}/diff`),
    diffFile: (id: string, path: string) =>
        request<DiffFileResponse>(
            `/api/runs/${encodeURIComponent(id)}/diff/file?path=${encodeURIComponent(path)}`,
        ),
};
