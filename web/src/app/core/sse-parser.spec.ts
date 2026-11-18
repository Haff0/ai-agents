import { SseParser } from './sse-parser';

describe('SseParser', () => {
  it('parses several events in one chunk and ignores heartbeat comments', () => {
    const events = new SseParser().push(
      'event: status\ndata: {"status":"Running"}\n\n: heartbeat\n\nevent: provider\ndata: {"runs":[]}\n\n',
    );
    expect(events).toEqual([
      { event: 'status', data: '{"status":"Running"}' },
      { event: 'provider', data: '{"runs":[]}' },
    ]);
  });

  it('joins an event split across chunks, including a split CRLF', () => {
    const parser = new SseParser();
    expect(parser.push('event: sta')).toEqual([]);
    expect(parser.push('tus\r')).toEqual([]);
    expect(parser.push('\ndata: {"a":')).toEqual([]);
    expect(parser.push('1}\r\n\r')).toEqual([]);
    expect(parser.push('\n')).toEqual([{ event: 'status', data: '{"a":1}' }]);
  });

  it('supports multi-line data, default event name, ids and bare CR line endings', () => {
    const parser = new SseParser();
    // `\r` cuối buffer có thể là nửa đầu của `\r\n`: event chỉ phát khi có byte kế tiếp.
    expect(parser.push('id: 7\rdata: line 1\rdata:line 2\r\r')).toEqual([]);
    expect(parser.push(': next')).toEqual([{ event: 'message', data: 'line 1\nline 2', id: '7' }]);
  });

  it('does not emit an event without data lines', () => {
    expect(new SseParser().push('event: status\n\n')).toEqual([]);
  });
});
