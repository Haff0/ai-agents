/** Response `text/event-stream` điều khiển được từ test: đẩy chunk rồi đóng. */
export class ControlledSse {
  private controller!: ReadableStreamDefaultController<Uint8Array>;
  private readonly encoder = new TextEncoder();
  readonly response: Response;

  constructor() {
    const stream = new ReadableStream<Uint8Array>({ start: (c) => (this.controller = c) });
    this.response = new Response(stream, { status: 200, headers: { 'Content-Type': 'text/event-stream' } });
  }

  send(chunk: string): void {
    this.controller.enqueue(this.encoder.encode(chunk));
  }

  event(name: string, data: unknown): void {
    this.send(`event: ${name}\ndata: ${JSON.stringify(data)}\n\n`);
  }

  close(): void {
    this.controller.close();
  }
}
