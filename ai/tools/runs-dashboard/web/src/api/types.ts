import type { RunActivity, RunEvent, RunState } from '../types/generated';

export interface RunSummary {
    runId: string;
    state: RunState;
    liveLogs: string[];
    hasPlan: boolean;
}
export interface RunsResponse {
    ok: boolean;
    runsRoot: string;
    active: string | null;
    runs: RunSummary[];
}
export interface Collection<T> {
    ok: boolean;
    runId: string;
    items: T[];
    hasMore: boolean;
    nextOffset?: number;
    reset?: boolean;
}
export interface ContentResponse {
    ok: boolean;
    runId: string;
    file?: string;
    exists: boolean;
    content: string;
    nextOffset?: number;
    reset?: boolean;
}
export interface DiffFile {
    path: string;
    status: string;
}
export interface DiffResponse {
    ok: boolean;
    runId: string;
    worktree?: string | null;
    files: DiffFile[];
}
export interface DiffFileResponse {
    ok: boolean;
    path: string;
    original: string;
    modified: string;
}
export interface StreamChange {
    runId: string;
    kind: 'state' | 'events' | 'activity' | 'plan' | 'live' | 'active' | 'resync';
    file?: string;
}
export type { RunActivity, RunEvent, RunState };
