import { describe, expect, it } from 'vitest';
import { getLogDelta, resolveLiveChunk } from './logDelta';

describe('getLogDelta', () => {
    it('returns only appended content', () =>
        expect(getLogDelta('abc', 'abcdef')).toEqual({ reset: false, text: 'def' }));
    it('resets when the content shrinks or prefix changes', () => {
        expect(getLogDelta('abcdef', 'abc')).toEqual({ reset: true, text: 'abc' });
        expect(getLogDelta('abcdef', 'abXdef')).toEqual({ reset: true, text: 'abXdef' });
    });
});

describe('resolveLiveChunk', () => {
    it('loads the initial tail without a reset and remembers its offset', () => {
        expect(resolveLiveChunk('', undefined, { content: 'hello', nextOffset: 5 })).toEqual({
            reset: false,
            text: 'hello',
            nextOffset: 5,
            snapshot: 'hello',
        });
    });

    it('writes byte-offset chunks past 60KB as pure appends without resetting', () => {
        const initial = resolveLiveChunk('', undefined, { content: 'a'.repeat(60000), nextOffset: 60000 });
        const second = resolveLiveChunk('', initial.nextOffset, {
            content: 'b'.repeat(1000),
            nextOffset: 61000,
        });
        const third = resolveLiveChunk('', second.nextOffset, { content: 'c'.repeat(500), nextOffset: 61500 });
        expect(second).toEqual({ reset: false, text: 'b'.repeat(1000), nextOffset: 61000, snapshot: '' });
        expect(third).toEqual({ reset: false, text: 'c'.repeat(500), nextOffset: 61500, snapshot: '' });
    });

    it('returns an empty delta when nothing new was appended', () => {
        expect(resolveLiveChunk('', 61500, { content: '', nextOffset: 61500 })).toEqual({
            reset: false,
            text: '',
            nextOffset: 61500,
            snapshot: '',
        });
    });

    it('resets and rewrites the tail when the server reports log rotation', () => {
        expect(
            resolveLiveChunk('a'.repeat(60000), 120000, { content: 'new', nextOffset: 3, reset: true }),
        ).toEqual({ reset: true, text: 'new', nextOffset: 3, snapshot: 'new' });
    });

    it('resets on the first load if the server says reset with no previous offset', () => {
        expect(resolveLiveChunk('', undefined, { content: 'tail', nextOffset: 4, reset: true })).toEqual({
            reset: true,
            text: 'tail',
            nextOffset: 4,
            snapshot: 'tail',
        });
    });

    it('falls back to content diffing for a legacy server without offsets', () => {
        expect(resolveLiveChunk('abc', undefined, { content: 'abcdef' })).toEqual({
            reset: false,
            text: 'def',
            nextOffset: undefined,
            snapshot: 'abcdef',
        });
        expect(resolveLiveChunk('abcdef', undefined, { content: 'abX' })).toEqual({
            reset: true,
            text: 'abX',
            nextOffset: undefined,
            snapshot: 'abX',
        });
    });

    it('resets when a server stops sending offsets mid-session', () => {
        expect(resolveLiveChunk('abc', 10, { content: 'abcdef' })).toEqual({
            reset: true,
            text: 'abcdef',
            nextOffset: undefined,
            snapshot: 'abcdef',
        });
    });
});
