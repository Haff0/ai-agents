import { describe, expect, it } from 'vitest';
import { encodePtyMessage, reconnectDelay } from './protocol';

describe('PTY protocol', () => {
    it('encodes input and resize JSON', () => {
        expect(encodePtyMessage({ type: 'input', data: 'ls\n' })).toBe('{"type":"input","data":"ls\\n"}');
        expect(encodePtyMessage({ type: 'resize', cols: 80, rows: 24 })).toBe(
            '{"type":"resize","cols":80,"rows":24}',
        );
    });
    it('uses capped exponential reconnect backoff', () => {
        expect([0, 1, 2, 3, 4, 5].map(reconnectDelay)).toEqual([1000, 2000, 4000, 8000, 15000, 15000]);
    });
});
