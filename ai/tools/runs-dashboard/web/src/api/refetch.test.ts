import { describe, expect, it } from 'vitest';
import { refetchTargets } from './refetch';

describe('SSE refetch mapping', () => {
    it('refreshes just affected run queries', () => {
        expect(refetchTargets({ runId: 'abc', kind: 'activity' })).toEqual([
            { runId: 'abc', query: 'run' },
            { runId: 'abc', query: 'activity' },
        ]);
    });
    it('refreshes runs for global active changes', () => {
        expect(refetchTargets({ runId: 'abc', kind: 'active' })).toEqual([{ runId: null, query: 'runs' }]);
    });
});
