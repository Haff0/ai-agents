> Project-specific snapshot of the wrapped Membership/Ticketing/Stock code (moved here from the shared docs). It was written before the code moved into `src/<repo>` and has not been re-verified against the current checkout; confirm any claim in code before relying on it.

# Current Architecture - Phat hien ban dau

## Tom tat

Tai thoi diem ghi tai lieu nay, workspace co hai source chinh da duoc research:

- `src\Membership\BoApi`
- `src\Ticketing\BoApi`

Cap nhat 2026-10-09: workspace con co source thu ba `src\Stock\BoApi` (`src\Stock\BoApi\BoApi.sln`, cung 7 project `BoApi`, `Services`, `Repositories`, `Entities`, `DTOs`, `Common`, `Infrastructure`). `src\Stock\BoApi\BoApi\BoApi.csproj` target `net8.0` va `global.json` pin SDK `8.0.100`, khac voi mo ta `.NET Core 3.1` ben duoi. Stock chua duoc research trong tai lieu nay; cac nhan xet ve kien truc, so lieu va flow ben duoi chi ap dung cho Membership va Ticketing.

Ca hai deu la ASP.NET Core API chay tren `.NET Core 3.1`, co cau truc project gan tuong tu nhau: `BoApi`, `Services`, `Repositories`, `Entities`, `DTOs`, `Common`, `Infrastructure`. Kien truc hien tai co dang layered architecture truyen thong: controller nhan request, goi service, service goi repository hoac dung truc tiep `DbContext`, sau do ghi database hoac goi tich hop ngoai.

Day la tai lieu ghi lai nhung gi da research duoc truoc khi dung lai, chua phai architecture review day du cua toan bo he thong.

## Pham vi va nguon da xem

Da xem cac nhom file sau:

- Solution/project files:
  - `src\Membership\BoApi\BoApi.sln`
  - `src\Ticketing\BoApi\BoApi.sln`
  - Cac `*.csproj` trong `src\Membership\BoApi` va `src\Ticketing\BoApi`
- Composition root va startup:
  - `src\Membership\BoApi\BoApi\Startup.cs`
  - `src\Ticketing\BoApi\BoApi\Startup.cs`
  - `src\Membership\BoApi\BoApi\Extensions\ServiceCollectionExtensions.cs`
  - `src\Ticketing\BoApi\BoApi\Extensions\ServiceCollectionExtensions.cs`
- Mot so entry point va flow tieu bieu:
  - `src\Membership\BoApi\BoApi\Controllers\GiftAidAllocationController.cs`
  - `src\Membership\BoApi\Services\Implement\MembershipGiftAidAllocationService.cs`
  - `src\Ticketing\BoApi\Services\Implement\TicketingBookingService.cs`
  - `src\Ticketing\BoApi\Services\Implement\MembershipService.cs`
  - `src\Ticketing\BoApi\Services\Common\Implement\MembershipServiceBase.cs`
  - `src\Membership\BoApi\Services\Implement\MembershipStripeService.cs`
  - `src\Membership\BoApi\Services\Implement\MembershipWebhookService.cs`
  - `src\Membership\BoApi\Services\Jobs\StripeJob.cs`
  - `src\Ticketing\BoApi\BoApi\Background\SqsBackgroundService.cs`
  - `src\Ticketing\BoApi\Services\Implement\CustomAmazonSQSService.cs`
- Docs hien co trong `documentation`:
  - `membership/membership-webhook-service.md`
  - `membership/membership-ticketing-gift-aid-allocation-api.md`
  - `ticketing/ticketing-gift-aid-allocation-sync-overview.md`
  - `ticketing/ticketing-gift-aid-allocation-caller-rules.md`
  - `membership/auto-renewal-debit-job-charge-stripe-for-member.md`
  - `membership/bo-membership-take-payment-membership.md`

## Quy mo source hien tai

So lieu dem nhanh tu file source:

| Area | Controllers | Services impl | Service interfaces | Repositories impl | Repository interfaces | Jobs | Entity files | DTO files |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `src\Membership\BoApi` | 44 | 44 | 42 | 34 | 34 | 9 | 448 | 83 |
| `src\Ticketing\BoApi` | 191 | 192 | 190 | 175 | 175 | 6 | 2198 | 309 |

Nhan xet ban dau: Ticketing lon hon Membership rat nhieu ve so controller/service/repository/entity. Mot so service trong Ticketing, vi du `TicketingBookingService`, gom nhieu luong nghiep vu lon trong mot class.

## Ban do project va layer hien tai

| Project | Vai tro hien tai | Phu thuoc chinh da thay |
| --- | --- | --- |
| `BoApi` | ASP.NET Core API host, controllers, middleware, filters, DI, Swagger, Hangfire dashboard, startup pipeline | `Common`, `DTOs`, `Entities`, `Repositories`, `Services` |
| `Services` | Xu ly nghiep vu, orchestration, jobs, email, payment, proxy, integration clients | `Common`, `DTOs`, `Entities`, `Repositories`; dong thoi reference nhieu package tich hop ngoai |
| `Repositories` | Repository pattern, generic repository, unit of work, mot so data-access method dac thu | `DTOs`, `Entities` |
| `Entities` | EF Core `DbContext`, entity models, migrations, mot so model lien quan persistence | `Common`, `Infrastructure`; package EF Core SQL Server, Dapper, Identity |
| `DTOs` | Request/response models, proxy models, view models, mapping helpers | `Common`, `Entities`, `Infrastructure` |
| `Common` | Constants, helpers, settings, localization, S3 helper, JWT/helper utilities | Nhieu package framework/integration nhu ASP.NET abstractions, configuration, Newtonsoft.Json, S3 |
| `Infrastructure` | Base entity abstractions nhu `BaseEntity`, `AuditableEntity`, interfaces entity | `Common`, EF Core |

## Dependency direction hien tai

Dependency direction hien tai chua giong Clean Architecture. Huong phu thuoc dang nghieng ve kieu layered/traditional va co nhieu chieu nguoc:

```mermaid
flowchart TD
    BoApi["BoApi/API Host"]
    Services["Services"]
    Repositories["Repositories"]
    DTOs["DTOs"]
    Entities["Entities + DbContext"]
    Common["Common"]
    Infrastructure["Infrastructure/BaseEntity"]
    External["External packages/services"]

    BoApi --> Services
    BoApi --> Repositories
    BoApi --> DTOs
    BoApi --> Entities
    BoApi --> Common

    Services --> Repositories
    Services --> DTOs
    Services --> Entities
    Services --> Common
    Services --> External

    Repositories --> DTOs
    Repositories --> Entities
    DTOs --> Entities
    Entities --> Infrastructure
    DTOs --> Infrastructure
    Entities --> Common
    Infrastructure --> Common
    Common --> External
```

Diem dang chu y:

- `BoApi.csproj` cua ca Membership va Ticketing reference truc tiep `Common`, `DTOs`, `Entities`, `Repositories`, `Services`.
- `Services.csproj` reference `Repositories`, `Entities`, `DTOs`, `Common`.
- `Repositories.csproj` reference ca `DTOs` va `Entities`.
- `DTOs.csproj` reference `Entities` va `Infrastructure`, vi vay DTO khong con la contract doc lap.
- `Entities.csproj` reference `Infrastructure` va `Common`.
- `Infrastructure.csproj` lai reference `Common`, trong khi ten `Infrastructure` hien tai thuc te dang chua base entity/core abstractions hon la infrastructure adapter.

## Composition root va runtime pipeline

Ca hai app dung `Startup` lam composition root.

Membership:

- `Startup.ConfigureServices` dang dang ky Redis/null Redis, CORS, DbContext, Identity, MVC, JWT, Azure AD bearer scheme, Swagger, repositories, services, SPA static files, custom services, IIS options va Hangfire.
- `ServiceCollectionExtensions.AddCustomDbContext` dang ky `LogDbContext` va `CustomerDbContext`.
- `RegisterApiRepositories`, `RegisterApiServices`, `RegisterCustomServices` dang ky repository/service/job classes bang DI.
- `Startup.Configure` cau hinh middleware, routing, authentication/authorization, controller route `api/{controller}/{action}/{id?}`, Hangfire dashboard, Swagger, SPA service, log4net, exception handler.
- Khi khong phai development, app chay EF migrations cho `LogDbContext`, `CustomerDbContext`, setup Hangfire recurring jobs, set Stripe API key, tao Firebase app.

Ticketing:

- Tuong tu Membership nhung co nhieu `DbContext` hon: `ApiDbContext`, `ProxyLessApiDbContext`, `TransactionDbContext`, `TicketingDbContext`, `TicketingTransactionDbContext`, `LogDbContext`, `TicketingCustomerDbContext`.
- Co `SqsBackgroundService` duoc dang ky qua `services.AddHostedService<SqsBackgroundService>()`.
- Co `RateLimitingMiddleware` trong pipeline.
- Khi khong phai development, app migrate nhieu database context, setup Hangfire jobs, set Stripe API key, enqueue mot so job khoi tao du lieu, tao Firebase app.

## Entry points da thay

| Entry point | File | Vai tro |
| --- | --- | --- |
| HTTP controllers | `BoApi\Controllers\*Controller.cs` | Nhan request API, validate model co ban, goi service |
| Proxy Membership tu Ticketing | `src\Ticketing\BoApi\BoApi\Controllers\MembershipProxyController.cs` | Forward `api/Members/{*any}` sang Membership API |
| Proxy Membership Website | `src\Ticketing\BoApi\BoApi\Controllers\MembershipWebsiteProxyController.cs` | Forward `api/Members/Website/{*path}` sang Membership API |
| Gift Aid Allocation API | `src\Membership\BoApi\BoApi\Controllers\GiftAidAllocationController.cs` | Membership nhan create/get/update/delete Gift Aid allocation tu Ticketing |
| Stripe webhook | `src\Membership\BoApi\BoApi\Controllers\MembershipWebhookController.cs` | Nhan webhook Stripe va enqueue Hangfire job xu ly webhook |
| Auto-renewal job | `src\Membership\BoApi\Services\Jobs\StripeJob.cs` | Chay renewal debit, tao Stripe payment intent, poll ket qua |
| Hangfire recurring jobs | `Services\Jobs\InitDailyJob.cs` cua hai app | Dang ky job dinh ky |
| SQS background consumer | `src\Ticketing\BoApi\BoApi\Background\SqsBackgroundService.cs` | Vong lap background doc SQS va xu ly transaction |

## Data flow tieu bieu: API request noi bo trong mot service

Flow tong quat dang thay o nhieu controller:

1. Request vao `BoApi\Controllers`.
2. Controller tao `ErrorModel` hoac check `ModelState`.
3. Controller goi interface service, vi du `IMembershipGiftAidAllocationService`.
4. Service xu ly business logic va truy cap `DbContext` truc tiep hoac thong qua repository.
5. Service goi `_dbContext.SaveChanges()` / `SaveChangesAsync()`.
6. Controller tra `Ok`, `BadRequest`, `NotFound`, `NoContent` tuy ket qua.

Vi du da xem:

- `GiftAidAllocationController.CreateGiftAidAllocationTicketing(...)` goi `_giftAidAllocationService.CreateTicketingGiftAidAllocation(...)`.
- `MembershipGiftAidAllocationService.CreateTicketingGiftAidAllocation(...)` tim `GiftAidDeclaration` theo `CustomerId`, update allocation cu hoac tao entity moi, sau do goi `_customerDbContext.SaveChanges()`.
- `UpdateTicketingGiftAidAllocation(...)` va `DeleteTicketingGiftAidAllocation(...)` co logic rieng cho allocation da claimed/chua claimed.

## Data flow tieu bieu: Ticketing dong bo Gift Aid sang Membership

Flow nay da co docs rieng, va source duoc kiem tra lai mot phan:

```mermaid
sequenceDiagram
    participant TicketingController as Ticketing API/Flow
    participant BookingService as TicketingBookingService
    participant MembershipProxy as MembershipService / MembershipServiceBase
    participant MembershipApi as Membership GiftAidAllocationController
    participant MembershipService as MembershipGiftAidAllocationService
    participant CustomerDb as CustomerDbContext

    TicketingController->>BookingService: payment/amendment/refund/cancel flow
    BookingService->>BookingService: CalculateGiftAid...
    BookingService->>MembershipProxy: GiftAidAllocationAsync(POST/PUT/DELETE)
    MembershipProxy->>MembershipApi: HTTP /api/Members/GiftAidAllocation...
    MembershipApi->>MembershipService: Create/Update/Delete allocation
    MembershipService->>CustomerDb: query GiftAidDeclaration + GiftAidAllocations
    MembershipService->>CustomerDb: SaveChanges()
```

Chi tiet da thay:

- `TicketingBookingService.SyncTicketingGiftAidAllocation(...)` la helper trung tam phia Ticketing.
- Neu `booking` null hoac `booking.IsGiftAid` false thi khong goi Membership.
- Neu full refund hoac amount `<= 0`, Ticketing goi Membership bang `DELETE Booking/{booking.Id}`.
- Neu la amendment, Ticketing goi `PUT Booking/{booking.Id}`.
- Neu la flow tao moi, Ticketing goi `POST api/Members/GiftAidAllocation`.
- `MembershipService.GiftAidAllocationAsync(...)` tao `GiftAidAllocationProxy`, build URL qua `MembershipServiceBase.BuildPath(...)`, forward HTTP request sang Membership API.
- Phia Membership, `MembershipGiftAidAllocationService` xu ly claimed/unclaimed allocation va ghi `CustomerDbContext.GiftAidAllocations`.

Rui ro da thay ngay trong flow nay:

- `SyncTicketingGiftAidAllocation(...)` dung `.Wait()` khi goi async HTTP proxy.
- Loi tu Membership API chua duoc thay la co retry/recovery ro rang trong scope da xem.
- `MembershipServiceBase` giu `protected HttpClient _httpClient = new HttpClient()` va co cho tao lai `new HttpClient()` trong `CallMembershipApiAsync(...)`, chua phai typed/named `HttpClientFactory`.

## Data flow tieu bieu: Membership Stripe payment/webhook

Tu docs hien co va code da xem:

1. Membership payment flow tao Stripe Checkout Session hoac PaymentIntent trong `MembershipStripeService` / `StripeHelper`.
2. He thong ghi `MemberBilling`, `MembershipTransaction`, `TransactionDetails`, `MemberCharge` va metadata lien quan.
3. Auto-renewal job `StripeJob.ChargeStripeForMember(...)` tao duplicate charge cho renewal, tao Stripe payment intent, ghi metadata `MemberChargeId`.
4. Stripe webhook vao `MembershipWebhookController`, controller enqueue Hangfire job goi `IMembershipWebhookService.HandleStripeWebhookAsync(...)`.
5. `MembershipWebhookService` validate signature, load `PaymentIntent`, doc metadata `MemberChargeId`, roi update membership state, transaction, billing, promo code, email/job tuy event.

Diem dang chu y:

- Payment flow va webhook flow cung cap nhat chung cac bang membership.
- Job polling va webhook deu co the cap nhat payment outcome, nen thu tu xu ly bat dong bo la rui ro can quan ly bang idempotency/concurrency.
- `MembershipWebhookService` co delay truoc khi xu ly webhook de doi payment processing hoan tat.
- `MembershipStripeService` la class lon, dung truc tiep `CustomerDbContext`, `StripeHelper`, `BackgroundJob`, email service va nhieu `SaveChanges()`.

## Data flow tieu bieu: SQS transaction queue trong Ticketing

Flow da xem:

1. `TransactionController` goi `ITransactionService.EnQueueTransactionsAmazonSQS(...)`.
2. `TransactionService.EnQueueTransactionsAmazonSQS(...)` serialize transaction model thanh JSON va tao `TransactionQueue`.
3. Service goi `ICustomAmazonSQSService.SendTransactionMessagesBatch(...)` hoac `SendTransactionMessage(...)`.
4. `SqsBackgroundService` chay nen, tao DI scope moi, lay `ICustomAmazonSQSService`, goi `StartTransactions(...)`.
5. `CustomAmazonSQSService.StartExcuteTransactions(...)` doc message tu SQS, deserialize body thanh `CreateTransactionModel`, goi `_singleTransactionService.CreateTransaction(...)`.
6. Neu thanh cong, service delete message khoi SQS; neu co loi thi log error/critical/warning.

Diem dang chu y:

- Consumer tao scope trong vong lap background, dung duoc scoped service.
- `ExecuteSingleTransaction(...)` dung `Task.Run(...)` de boc method sync `CreateTransaction(...)`.
- Khi co exception, code co `_context.ChangeTracker.Clear()` de tranh EF tracker bi dirty tiep tuc anh huong message sau.

## Cross-cutting concerns da thay

| Concern | Cach hien tai |
| --- | --- |
| Authentication | JWT bearer qua `AddJWT()`, them Azure AD bearer scheme `"bearer2"` |
| Authorization | Custom filters nhu `CustomAuthorizeAttribute`, `TicketingCustomAuthorizationFilter`; mot so proxy copy custom auth header |
| Validation | Controller check `ModelState`/`ErrorModel`; service tu add error vao `ErrorModel` |
| Error handling | Custom exception handler qua `ConfigureExceptionHandler`; service bat exception va log trong mot so flow |
| Logging | Serilog AWS/file, log4net, EF/log contexts |
| Background jobs | Hangfire recurring/enqueued/scheduled jobs |
| Background services | Ticketing co `SqsBackgroundService` |
| Persistence | EF Core DbContext + migrations; mot so package Dapper/stored-procedure style co dau hieu xuat hien |
| Caching | Redis/null Redis, SQL distributed cache, mot so service `IRedisCachingService` |
| External integrations | Stripe, AWS SQS/S3, Firebase, Shopify, SendGrid/Mailjet, SFTP, WorldPay/Pay360, Loqate, Microsoft Graph |

## Uu diem hien tai

| Uu diem | Bang chung | Gia tri |
| --- | --- | --- |
| Co project/module separation co ban | Moi solution tach `BoApi`, `Services`, `Repositories`, `Entities`, `DTOs`, `Common`, `Infrastructure` | De tim vi tri controller/service/repository/entity hon so voi mot project duy nhat |
| DI duoc tap trung tai composition root | `Startup.ConfigureServices`, `RegisterApiRepositories`, `RegisterApiServices`, `RegisterCustomServices` | Co mot noi chinh de nhin service/repository registration |
| Controller phan lon goi qua interface service | Nhieu controller constructor nhan `I...Service` | Presentation layer khong phai luc nao cung nam business logic truc tiep |
| Co repository va unit-of-work pattern | `Repositories\Common`, `IUnitOfWork`, `GenericRepository` | Tao lop data access quen thuoc, co the la diem bat dau de tach port/interface |
| Co background processing rieng | Hangfire jobs va `SqsBackgroundService` | Xu ly duoc async/background flows nhu renewal, email, SQS transaction |
| Existing docs da ghi mot so flow nghiep vu quan trong | Cac docs Gift Aid, Stripe webhook, renewal job | Co nen tang de tiep tuc architecture docs theo feature flow |

## Nhuoc diem va rui ro hien tai

| Nhuoc diem/rui ro | Bang chung da thay | Tac dong |
| --- | --- | --- |
| Dependency direction chua theo Clean Architecture | `DTOs` reference `Entities`; `Entities` reference `Infrastructure`; `Services` reference truc tiep `Repositories`, `Entities`, `DTOs` | Core/domain kho tach khoi framework/persistence; DTO va entity bi dinh nhau |
| `Services` dang om ca application logic lan infrastructure integration | `Services.csproj` reference Stripe, Hangfire, AWS SQS, Shopify, SendGrid, Redis, Firebase, SFTP... | Use case kho test doc lap; kho thay doi provider |
| Service classes co xu huong qua lon | `TicketingBookingService` co nhieu nghin dong va nhieu `SaveChanges`; `MembershipStripeService` gom nhieu Stripe/payment paths | Kho bao tri, kho review, de regression khi sua mot flow |
| Persistence logic khong chi nam trong repository | Service dung truc tiep nhieu `DbContext`, vi du `MembershipGiftAidAllocationService`, `MembershipStripeService`, `TicketingBookingService` | Repository layer khong con la boundary ro rang; transaction boundary bi phan tan |
| Transaction boundary phan tan | Nhieu `SaveChanges()` trong mot service/flow; Ticketing booking service save vao `_dbContext`, `_stockDbContext`, `_customerDbContext` | De co partial update khi mot buoc sau fail |
| Async bi block bang `.Wait()`/`.Result` | Gift Aid sync, SQS send, email/render/cache, Stripe/member flows co `.Wait()`/`.Result` | Tang nguy co deadlock/thread starvation, kho scale |
| HTTP proxy tu tao `HttpClient` | `MembershipServiceBase` giu va tao `HttpClient` truc tiep | Kho quan ly connection lifetime, retry, timeout, resiliency |
| Domain model bi gan voi EF/framework | Entities chua `DbContext`, IdentityDbContext, EF packages; entity base nam trong project ten `Infrastructure` | Domain rule kho tach thanh pure domain |
| Khong co test project trong cac solution | Doi chieu 2026-10-09: ca ba `BoApi.sln` (Membership, Ticketing, Stock) chi co 7 project san xuat, khong co `*Test*.csproj`; `src\Ticketing\BoApi\Tests` ton tai nhung rong. Kiem thu nam ngoai solution, o workspace: `tests\ticketing\GiftAidRegression\GiftAidRegression.csproj` va `tests\PostmanTest\PostmanPlaywrightRunner` | Refactor kien truc van rui ro ngoai pham vi Gift Aid/Postman neu khong them characterization tests |

## Clean Architecture target state de huong toi

Mapping de xuat:

| Target layer | Trach nhiem | Code hien tai co the di chuyen/anh xa |
| --- | --- | --- |
| Domain | Entity thuan, value object, domain rule, domain event, enum business | Mot phan trong `Entities`, `Common\Constant`, cac rule nam trong service lon |
| Application | Use cases, commands/queries, validators, ports/interfaces, transaction orchestration | Phan nghiep vu trong `Services\Implement`, interfaces trong `Services\Interface` sau khi lam sach |
| Infrastructure | EF Core DbContext/repositories, Stripe/AWS/Shopify/email/SFTP/HTTP adapters, Hangfire implementation | `Entities` persistence, `Repositories`, `Services\Helper`, integration service classes |
| Presentation | Controllers, filters, request/response contracts, API auth, model binding | `BoApi\Controllers`, `BoApi\Filters`, API models |
| Shared Kernel | Types dung chung that su on dinh giua bounded contexts | Mot phan nho trong `Common`; can tranh bien thanh dumping ground |

Huong dependency mong muon:

```mermaid
flowchart TD
    Presentation["Presentation/API"]
    Application["Application/Use Cases"]
    Domain["Domain"]
    Infrastructure["Infrastructure/Adapters"]

    Presentation --> Application
    Application --> Domain
    Infrastructure --> Application
    Infrastructure --> Domain
    Presentation --> Infrastructure
```

Nguyen tac: Application khai bao interface/port, Infrastructure implement. Domain khong reference EF, ASP.NET, Stripe, Hangfire, Redis, SQS, email provider.

## Ke hoach chuyen doi dan sang Clean Architecture

### Phase 1: Dong bang hanh vi va ve boundary hien tai

- Viet characterization tests cho cac flow rui ro cao truoc: Membership Stripe payment/webhook, auto-renewal, Ticketing booking payment/refund/Gift Aid sync, SQS transaction create.
- Tao architecture decision record ngan cho dependency direction hien tai.
- Them docs flow theo tung bounded context: Membership, Ticketing/Booking, Stock/Transaction, Payment, Sync.
- Do not rewrite. Muc tieu phase nay la co safety net va map boundary.

### Phase 2: Tach use case moi theo chuan truoc

- Voi feature moi hoac bug fix lon, tao use-case class nho theo action, vi du `SyncTicketingGiftAidAllocationUseCase`, `TakeMembershipPaymentUseCase`.
- Controller chi map request/response va goi use case.
- Use case nhan input model rieng, tra output/result rieng, khong tra truc tiep EF entity.
- Van co the goi repository/DbContext hien tai qua adapter de tranh rewrite lon.

### Phase 3: Dua interfaces/ports vao Application

- Dinh nghia ports cho cac integration: Stripe, Membership API proxy, SQS, Email, Redis cache, Clock, File/S3.
- Chuyen implementation hien tai sang Infrastructure adapters.
- Bat dau thay static helper/integration direct calls bang injected interface trong cac flow dang sua.

### Phase 4: Tach persistence ra khoi domain/application

- Khong cho DTO/use case moi reference EF entity truc tiep.
- Tao application DTO/input/output rieng cho flow moi.
- Tach domain rule khoi `DbContext` query/update logic: rule tinh Gift Aid, payment status transition, retry decision, refund decision.
- Khi can, dung mapper o boundary Infrastructure/Application thay vi cho DTO phụ thuoc `Entities`.

### Phase 5: Tach dan service lon theo feature

- Tach `TicketingBookingService` theo nhom use case: payment, amendment, refund, cancellation, Gift Aid sync, email scheduling.
- Tach `MembershipStripeService` theo nhom: checkout session, existing-card payment, completion, failure handling, gateway fee, renewal.
- Moi lan tach mot flow, giu public behavior va route cu.
- Sau moi flow, them/giu tests va xoa code du thua neu khong con caller.

### Phase 6: Cai thien async/resiliency

- Thay `.Wait()`/`.Result` bang async end-to-end cho flow moi/refactor.
- Dung `IHttpClientFactory` cho Membership proxy va external HTTP clients.
- Them timeout/retry/circuit policy o adapter layer, khong rai trong business service.
- Kiem soat idempotency cho webhook, SQS, Hangfire retry.

## Candidate tickets ban dau

| Priority | Ticket | Ly do |
| --- | --- | --- |
| High | Them characterization tests cho Gift Aid sync Ticketing -> Membership | Flow cross-service, co POST/PUT/DELETE va claimed/unclaimed logic |
| High | Tao `IMembershipApiClient` dung `IHttpClientFactory` thay cho direct `HttpClient` trong proxy | Giam coupling va tang resiliency cho cross-service calls |
| High | Tach `SyncTicketingGiftAidAllocation` thanh use case/adapter rieng | Day la flow nho, co boundary ro, phu hop lam pilot Clean Architecture |
| High | Giam `.Wait()` trong Gift Aid sync va SQS enqueue path | Giam rui ro blocking/deadlock |
| Medium | Tao Application result model chung thay vi truyen `ErrorModel` mutation khap layer | Lam ro input/output use case |
| Medium | Di chuyen Stripe calls sau interface, uu tien `TakePaymentMembership` va webhook handling | Tach provider khoi application logic |
| Medium | Viet ADR ve target project structure | Giam tranh cai khi migrate dan |
| Low | Doi ten/lai vai tro project `Infrastructure` hien tai | Project nay dang chua base entity/core abstractions, ten hien tai gay nham lan |

## Assumptions va unknowns

- Chua research het tat ca controller/service/repository vi user yeu cau dung research va ghi lai phan da tim duoc.
- Chua build solution, chua chay tests.
- Chua xac minh day du tat ca bounded contexts trong Ticketing vi source rat lon.
- Chua kiem tra day du frontend/SPA trong `ClientApp`.
- Chua ket luan database schema tong the ngoai nhung `DbContext` da thay.
- Chua danh gia chinh xac circular dependency o muc namespace/class; moi ghi nhan project reference va pattern su dung da thay.

