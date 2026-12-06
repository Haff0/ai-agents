import { describe, expect, it } from 'vitest';
import { getLogDelta } from './logDelta';

describe('getLogDelta', () => {
    it('returns only appended content', () =>
        expect(getLogDelta('abc', 'abcdef')).toEqual({ reset: false, text: 'def' }));
    it('resets when the content shrinks or prefix changes', () => {
        expect(getLogDelta('abcdef', 'abc')).toEqual({ reset: true, text: 'abc' });
        expect(getLogDelta('abcdef', 'abXdef')).toEqual({ reset: true, text: 'abXdef' });
    });
});
