import { describe, expect, it, vi } from 'vitest';
import { cleanTokenHash, parseHash, setRunHash } from './hash';

describe('dashboard hash', () => {
    it('parses token and run values', () => {
        expect(parseHash('#token=secret&run=abc')).toEqual({ token: 'secret', runId: 'abc' });
    });
    it('removes token from URL while preserving run', () => {
        window.history.replaceState(null, '', '/#token=secret&run=abc');
        expect(cleanTokenHash()).toBe('secret');
        expect(window.location.hash).toBe('#run=abc');
    });
    it('keeps run selection synchronized in hash', () => {
        const replace = vi.spyOn(window.history, 'replaceState');
        setRunHash('next');
        expect(replace).toHaveBeenCalledWith(null, '', expect.stringContaining('#run=next'));
        replace.mockRestore();
    });
});
