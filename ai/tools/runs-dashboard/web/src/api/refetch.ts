import type { StreamChange } from './types';

export type QueryKey = 'runs' | 'run' | 'events' | 'activity' | 'plan' | 'live';
export interface RefetchTarget {
    runId: string | null;
    query: QueryKey;
}

export function refetchTargets(change: StreamChange): RefetchTarget[] {
    if (change.kind === 'active' || change.kind === 'resync') return [{ runId: null, query: 'runs' }];
    const targets: RefetchTarget[] = [{ runId: change.runId, query: 'run' }];
    const queries: Record<Exclude<StreamChange['kind'], 'active' | 'resync'>, QueryKey[]> = {
        state: ['runs'],
        events: ['events'],
        activity: ['activity'],
        plan: ['plan'],
        live: ['live'],
    };
    return [...targets, ...queries[change.kind].map((query) => ({ runId: change.runId, query }))];
}
