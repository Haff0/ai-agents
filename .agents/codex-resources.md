# Codex Resources - Remote AI Task Runner

## Muc tieu

Thiet ke he thong de mot may chinh chay API/worker AI thuong truc, trong khi may khac chi can dung terminal de gui lenh ngan gon va nhan ket qua.

He thong phu hop voi workflow:

```powershell
aitask "fix duplicate charge"
```

Lenh tren gui HTTP request den API tren may chinh thong qua Cloudflare Tunnel. API tiep nhan yeu cau, tao work request, dieu phoi agent xu ly repo/code, roi tra ket qua de CLI hien thi tren man hinh.

## Phan cong may

### May A - server chay thuong truc

May A la noi chay toan bo backend va cong viec nang:

- ASP.NET Core API lang nghe port `5000`.
- Cloudflare Tunnel chay song song de mo API ra internet qua URL HTTPS.
- Ket noi ra Claude/GPT API de phan tich, lap ke hoach va sua code.
- Ket noi Qdrant Cloud de luu/tim kiem ngu canh neu can RAG.
- Clone repo tu GitHub ve workspace tam.
- Chay pipeline xu ly task.
- Commit/push ket qua len GitHub hoac tra ve patch/output.

Thanh phan goi y:

- `Hrm.Api`: nhan HTTP request tu CLI.
- `Hrm.Application`: xu ly use case tao work request.
- `Hrm.Infrastructure`: luu tru, message bus, ket noi ngoai.
- `Hrm.Worker`: consume work request va chay cac agent.
- Cloudflare Tunnel: expose `http://localhost:5000`.

### May B - client terminal

May B chi can mot CLI nho:

- Khong can cai SDK, Docker, Qdrant, hay API key AI.
- Chi can file CLI `aitask`.
- Doc cau hinh URL API tu file config hoac bien moi truong.
- Gui request HTTP den Cloudflare URL cua May A.
- In ket qua xu ly ra terminal.

Vi du:

```powershell
aitask "fix duplicate charge"
aitask "add validation for employee email" --repo https://github.com/org/project
aitask status 8f4dfb1a-2d75-43a1-aaba-8fb69ac6e92f
```

## Cloudflare Tunnel

### URL tam thoi

Cloudflare Tunnel mien phi co the tao URL dang:

```text
https://your-name.trycloudflare.com
```

URL nay co the thay doi moi lan khoi dong tunnel. Cach nay phu hop de thu nghiem nhanh.

Lenh chay tren May A:

```powershell
cloudflared tunnel --url http://localhost:5000
```

Sau khi tunnel chay, copy URL HTTPS vao cau hinh CLI tren May B.

### URL co dinh

Neu muon URL khong doi, dung domain rieng va Cloudflare account:

- Tro domain ve Cloudflare.
- Tao named tunnel.
- Gan hostname co dinh, vi du `https://ai-runner.example.com`.
- CLI May B luu hostname nay mot lan va dung lau dai.

Phan nay mat them khoang 15 phut setup, nhung giam loi do URL thay doi.

## API contract de xuat

### Tao task

`POST /api/work-requests`

Request:

```json
{
  "title": "fix duplicate charge",
  "description": "Fix duplicate charge",
  "repoUrl": "https://github.com/org/repo",
  "branch": "main",
  "mode": "patch"
}
```

Response:

```json
{
  "id": "8f4dfb1a-2d75-43a1-aaba-8fb69ac6e92f",
  "correlationId": "0HN...",
  "status": "queued"
}
```

### Xem trang thai task

`GET /api/work-requests/{id}`

Response:

```json
{
  "id": "8f4dfb1a-2d75-43a1-aaba-8fb69ac6e92f",
  "status": "running",
  "summary": "Planning implementation",
  "updatedAt": "2026-04-27T04:30:00Z"
}
```

### Lay ket qua task

`GET /api/work-requests/{id}/result`

Response:

```json
{
  "id": "8f4dfb1a-2d75-43a1-aaba-8fb69ac6e92f",
  "status": "completed",
  "result": {
    "summary": "Fixed duplicate charge guard in billing flow.",
    "branch": "codex/fix-duplicate-charge",
    "pullRequestUrl": "https://github.com/org/repo/pull/123",
    "logs": [
      "Cloned repository",
      "Implemented idempotency check",
      "Ran tests"
    ]
  }
}
```

## CLI contract de xuat

CLI `aitask` nen ho tro toi thieu:

```powershell
aitask "fix duplicate charge"
aitask "fix duplicate charge" --repo https://github.com/org/repo
aitask status <workRequestId>
aitask result <workRequestId>
aitask config set-url https://your-name.trycloudflare.com
```

Cau hinh CLI co the luu tai:

```text
%USERPROFILE%\.aitask\config.json
```

Noi dung:

```json
{
  "apiBaseUrl": "https://your-name.trycloudflare.com",
  "defaultRepoUrl": "https://github.com/org/repo"
}
```

## Luong xu ly tong quat

1. May A chay ASP.NET Core API tai `http://localhost:5000`.
2. May A chay Cloudflare Tunnel de tao URL HTTPS public.
3. May B go `aitask "..."`.
4. CLI May B gui `POST /api/work-requests` den URL Cloudflare.
5. API May A tao work request va tra ve `id`.
6. Worker May A nhan request, clone repo, phan tich, sua code, test.
7. Worker push branch/PR hoac luu ket qua.
8. CLI poll trang thai/result va in ket qua.

## Bao mat toi thieu

Khong nen de API Cloudflare public ma khong co lop bao ve. Can it nhat mot trong cac cach sau:

- Shared API token: CLI gui header `X-AITask-Token`.
- Cloudflare Access: chi user duoc phep moi truy cap.
- Allowlist IP neu moi truong on dinh.

De bat dau nhanh, dung shared token:

```http
X-AITask-Token: <secret>
```

API May A doc token tu bien moi truong:

```powershell
$env:AITASK_API_TOKEN="..."
```

## Qdrant Cloud Source Code Search

Qdrant khong nen duoc xem nhu text search. Vai tro cua no la semantic search cho source code: nguoi dung hoi theo y nghia nghiep vu, he thong tim dung file/method lien quan ngay ca khi code khong chua dung tu khoa do.

Can tach ro 2 giai doan o muc he thong:

1. Index: dua source code vao Qdrant.
2. Query: tim context lien quan khi nhan task.

Nhung trong giai doan Index, chunk va vector khong duoc tach roi. Moi point upsert vao Qdrant bat buoc phai co `vector + payload`.

Flow index that su:

```text
Doc file source
    |
Chia chunk theo method/class/config/sql unit
    |
Tao embed text tu metadata + summary + raw content
    |
Goi OpenAI Embedding API
    |
Nhan vector
    |
Upsert vao Qdrant: id + vector + payload
```

Neu chi co chunk text ma chua co vector thi chua phai index Qdrant. Do chi la preview/prepare chunks.

### Collection schema

Tao 3 collection rieng, khong tron chung:

```text
csharp_code   -> chua .cs files
sql_scripts   -> chua .sql files
config_files  -> chua .json, .yaml, .yml files
```

Ly do tach collection:

- Khi sua bug logic, thuong chi can query `csharp_code`.
- Khi tim migration, chi can query `sql_scripts`.
- Khi tim secret, endpoint, connection string, uu tien `config_files`.
- Giam nhieu va tang chat luong top results.

### Chunking strategy

#### C# files

Chia theo method, khong chia may moc theo dong:

```text
1 method = 1 chunk
Kem theo: class name, namespace, XML doc comment neu co
Neu method dai hon 100 dong thi chia tiep thanh sub-chunk
```

Neu class co cac khai bao quan trong nhu constructor, fields, dependency injection, co the tao them chunk `class` de AI hieu dependency cua methods.

#### SQL files

Chia theo don vi SQL co y nghia:

```text
1 stored procedure = 1 chunk
1 migration script = 1 chunk
1 SELECT/INSERT/UPDATE/MERGE lon = 1 chunk
```

Voi migration file ngan, co the giu ca file lam mot chunk `migration`.

#### JSON/YAML files

Chia theo section:

```text
appsettings.json     -> moi top-level key = 1 chunk
docker-compose.yml   -> moi service = 1 chunk
```

Vi du `ConnectionStrings`, `Logging`, `Jwt`, `Stripe`, `OpenAI`, `Qdrant` moi muc nen la mot chunk rieng.

### Payload moi chunk

Moi vector trong Qdrant can luu metadata de filter, xoa, re-index va dua context ve prompt:

```json
{
  "repo_url": "https://github.com/org/repo",
  "repo_name": "repo",
  "branch": "main",
  "file_path": "Services/Stripe/MembershipStripeService.cs",
  "file_type": "csharp",
  "chunk_type": "method",
  "class_name": "MembershipStripeService",
  "method_name": "ChargeStripeForMember",
  "namespace": "BoApi.Services.Stripe",
  "content": "source code thật của chunk đó",
  "summary": "Charge thẻ Stripe cho member khi renewal, xử lý retry nếu fail.",
  "last_indexed": "2026-04-27T04:30:00Z",
  "git_hash": "file blob hash"
}
```

Bat buoc nen co:

- `repo_url`, `branch`: de cung mot Qdrant Cloud co the index nhieu repo/branch.
- `file_path`: de AI sua dung file.
- `chunk_type`: de filter method/config/migration.
- `content`: raw source that su, dung de dua vao prompt sau khi query.
- `summary`: mo ta ngan gon de tang chat luong embedding.
- `git_hash`: hash cua file luc index, dung cho incremental re-index.

### Embedding strategy

Khong embed raw code truc tiep. Nen embed mot van ban tong hop co ca metadata, summary va code:

```text
[C# method] ChargeStripeForMember trong class MembershipStripeService
Namespace: BoApi.Services.Stripe
File: Services/Stripe/MembershipStripeService.cs
Mo ta: Charge the Stripe card for a member during renewal and retries failed payments.
---
{raw code}
```

Voi config:

```text
[config] Section Stripe trong appsettings.json
File: src/Api/appsettings.json
Mo ta: Stores Stripe API keys, webhook secret, and payment retry settings.
---
{raw json section}
```

Voi SQL:

```text
[SQL migration] Add payment idempotency columns
File: migrations/20260427_add_payment_idempotency.sql
Mo ta: Adds IdempotencyKey and unique index to Payments to prevent duplicate charge.
---
{raw sql}
```

`summary` nen duoc sinh bang AI trong luc index. Neu muon tiet kiem token luc MVP, co the dung heuristic summary truoc: lay namespace, class, method, ten file, XML comments, va signature.

### Query types

#### Kieu 1 - Tim theo mo ta nghiep vu

```text
Input: "cho nao xu ly renewal subscription"
Collection: csharp_code
Filter: repo_url, branch neu co
Top: 5
Output: method_name, class_name, file_path, score, content
```

#### Kieu 2 - Tim bug theo error message

```text
Input: "NullReferenceException tai PaymentMethod"
Collection: csharp_code
Filter: chunk_type = "method"
Top: 5
Output: class_name, method_name, file_path, score, content
```

#### Kieu 3 - Tim config lien quan

```text
Input: "Stripe secret key config o dau"
Step 1: query config_files
Step 2: neu best score < 0.70 thi query them csharp_code
Step 3: merge results va sort theo score
```

#### Kieu 4 - Tim migration SQL

```text
Input: "migration nao them column vao bang Payments"
Collection: sql_scripts
Filter: chunk_type = "migration"
Top: 3
Output: file_path, score, content
```

### Score threshold

Dung threshold de tranh dua context sai vao prompt:

```text
score > 0.80       -> rat lien quan, dung ngay
score 0.60 - 0.80  -> co the lien quan, dung nhung can canh bao/tham chieu them
score < 0.60       -> bo qua
```

Neu khong co chunk nao `score > 0.60`, API/worker nen tra ve message:

```text
Khong tim thay context lien quan trong codebase.
```

### Incremental re-index

Khong index lai toan bo repo moi lan co commit moi. Moi lan pull code moi:

1. Tinh `git_hash` cho tung file can index.
2. So sanh voi `git_hash` dang luu trong Qdrant payload.
3. File hash khac: xoa chunks cu cua file do, index lai.
4. File hash giong: bo qua.
5. File da bi xoa khoi repo: xoa chunks cu theo `repo_url`, `branch`, `file_path`.

Nen tao filter delete theo:

```json
{
  "repo_url": "https://github.com/org/repo",
  "branch": "main",
  "file_path": "Services/Stripe/MembershipStripeService.cs"
}
```

### Script indexer MVP tren May A

Script PowerShell:

```text
src/Hrm.Indexer (hrm-index)
```

Script nay doc source code trong repo, chia chunk, tao embedding va upsert len Qdrant Cloud.

Co 2 che do chay:

```text
Preview mode:
  - mac dinh
  - chi tao file preview text de xem chunk va text gui di embedding
  - khong goi OpenAI Embedding API
  - khong tao vector
  - khong ghi vao Qdrant

Real indexing mode:
  - bat bang -EnableQdrant
  - goi OpenAI Embedding API cho tung chunk
  - tao vector
  - upsert vector + payload vao Qdrant
```

Bien moi truong can co:

```powershell
$env:QDRANT_ENDPOINT="https://xxx.qdrant.io"
$env:QDRANT_API_KEY="..."
$env:OPENAI_API_KEY="..."
```

Chay preview cho repo hien tai:

```powershell
dotnet run --project src/Hrm.Indexer -c Release -- `
  --repo-path "D:\git\AI-Tool-Management" `
  --branch "main"
```

Chay index that cho repo hien tai:

```powershell
dotnet run --project src/Hrm.Indexer -c Release -- `
  --repo-path "D:\git\AI-Tool-Management" `
  --branch "main" `
  --enable-qdrant
```

Chay index that cho repo clone khac:

```powershell
dotnet run --project src/Hrm.Indexer -c Release -- `
  --repo-path "D:\work\some-repo" `
  --repo-url "https://github.com/org/some-repo" `
  --branch "main" `
  --enable-qdrant
```

Script tu tao cac collection neu chua co:

```text
csharp_code
sql_scripts
config_files
```

Mac dinh embedding model:

```text
text-embedding-3-small
```

Neu dung model embedding khac, set them:

```powershell
$env:EMBEDDING_MODEL="..."
$env:EMBEDDING_SIZE="1536"
```

### Query flow khi nhan task

```text
May B go: "fix duplicate charge in StripeService"
        |
May A nhan work request
        |
Worker embed cau hoi thanh vector
        |
Query Qdrant: collection = csharp_code, chunk_type = method, top = 5
        |
Loc score > 0.60
        |
Lay content + file_path + class_name + method_name
        |
Dua context vao prompt cho Claude/GPT cung task goc
        |
AI sinh patch dung file, dung method
```

### Service boundaries de xuat

Trong codebase nen tach cac abstraction:

```text
ICodeIndexer
  - IndexRepositoryAsync(repoPath, repoUrl, branch, ct)
  - ReindexChangedFilesAsync(repoPath, repoUrl, branch, ct)

ICodeChunker
  - ChunkAsync(filePath, content, ct)

ICodeSearch
  - SearchAsync(query, searchOptions, ct)

IEmbeddingService
  - EmbedAsync(text, ct)

IQdrantCodeStore
  - UpsertChunksAsync(collection, chunks, ct)
  - SearchAsync(collection, vector, filter, top, ct)
  - DeleteFileChunksAsync(repoUrl, branch, filePath, ct)
```

### Ket qua search dua vao AI prompt

Prompt context nen ngan, uu tien top chunks:

```text
Relevant code context:

1. Services/Stripe/MembershipStripeService.cs
   Class: MembershipStripeService
   Method: ChargeStripeForMember
   Score: 0.86
   Summary: Charge Stripe card for renewal and retry failed payment.
   Code:
   ```csharp
   ...
   ```
```

Neu co nhieu chunk cung file/class, nen gom lai theo file de prompt de doc hon.

## Backlog trien khai

### API server tren May A

- Mo rong `CreateWorkRequestRequest` de nhan `repoUrl`, `branch`, `mode`.
- Tra ve `status = queued` khi tao request.
- Them endpoint `GET /api/work-requests/{id}`.
- Them endpoint `GET /api/work-requests/{id}/result`.
- Them middleware/API filter kiem tra `X-AITask-Token`.
- Them persistence that su thay cho in-memory neu can theo doi task lau dai.

### Worker tren May A

- Clone repo vao thu muc workspace rieng theo `workRequestId`.
- Pull code moi va chay incremental re-index vao Qdrant.
- Query Qdrant de lay context lien quan truoc khi goi AI.
- Tao branch `codex/<slug-task>`.
- Goi planner/executor agent.
- Chay test/build.
- Commit va push neu thanh cong.
- Luu logs, branch, PR URL/result.

### CLI tren May B

- Tao CLI nho bang PowerShell script, .NET single-file app, hoac Node executable.
- Ho tro cau hinh `apiBaseUrl`.
- Gui request kem token.
- Poll den khi task `completed`/`failed`.
- In summary, branch, PR URL, va logs quan trong.

## Huong uu tien

Nen lam theo thu tu:

1. API server May A: chot contract va endpoint.
2. CLI client May B: gui task va poll ket qua.
3. Worker pipeline: clone repo, execute, push.
4. Cloudflare URL co dinh va bao mat.

Voi repo hien tai, buoc tiep theo hop ly la hoan thien API server truoc, vi `WorkRequestsController` da co endpoint tao request MVP.
