# Generated API v1 client for browser/Angular

`api.ts` is generated entirely from `documentation/api/openapi/v1.json`; do not hand-copy DTOs. The module has no runtime dependency and does not persist credentials. It exposes all canonical operations, typed path/query/body/result shapes, structured HTTP errors and fetch streams/blobs. The Angular dashboard from plan009 is not present in this repository yet; it can import this module or wrap it in an Angular service.

```typescript
import { HrmApiClient, HrmApiError } from './api';

const client = new HrmApiClient('https://example.invalid/', () => sessionApiKey);
const page = await client.request('GET /api/v1/work-requests', {
  path: {}, query: { limit: 20 }
});
if (page.nextCursor) {
  await client.request('GET /api/v1/work-requests', {
    path: {}, query: { limit: 20, cursor: page.nextCursor }
  });
}
```

Keep `sessionApiKey` in memory. To handle errors, catch `HrmApiError` and use `status`, `errorCode`, `traceId`, `retryAfterSeconds`; messages are display text. Unknown server codes have a generic fallback. The client rejects redirects, preserves a reverse-proxy base prefix and sends credentials only to API-key operations; supply configured webhook signature headers explicitly for webhook operations. Use `headers: { 'Idempotency-Key': originalKey }` for retryable commands. Stream-consuming UI code must handle disconnect/reconnect separately; no automatic paid command retry occurs.

Generate from the repository root with `python3 scripts/api-contract.py typescript`, install with `npm ci --prefix clients/typescript --ignore-scripts` and typecheck with `npm run build --prefix clients/typescript`. See [the API contract](../../documentation/api/api-contract.md) for compatible changes, cursor lifetime and legacy deprecation.
