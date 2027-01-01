# Knowledge changelog

Nhật ký do routine `daily-knowledge-distill` ghi sau mỗi lượt (mới nhất ở trên): thẻ mới, thẻ sửa, thẻ gỡ và mục bị loại ở cả hai tầng kiến thức. Đây là chỗ người dùng review; muốn đổi cách hệ thống học thì sửa `ai-project/routines/daily-knowledge-distill/SKILL.md` hoặc skill `knowledge-capture`. Thiết kế: [plan 084](../ai-plans/084-knowledge-tiers.md).

## 2027-01-01

- Thẻ mới, dự án (`documentation/membership/knowledge/direct-debit.md`): `K-direct-debit-003` (device sync trả transaction Pending kèm cờ chờ DD), `K-direct-debit-004` (StripeJob bật cờ cho mọi phương thức).
- Thẻ sửa, thẻ gỡ: không có.
- Mục bị loại: lỗi số tiền email thất bại (đã có ở `K-email-003`); worktree lỗi đường dẫn sau khi đổi tên thư mục (đã có ở `K-git-003`).
- Session đã đọc: 1 (5beee32e).

## 2026-12-31

Lượt sau (cùng ngày):

- Thẻ mới, dự án (`documentation/membership/knowledge/plan-change.md`): `K-plan-change-008` (Back Office xử lý ba chiều đổi gói), `009` (upgrade Back Office thiếu bước bảo vệ; lỗi đã bị loại ở lượt trước nay đã xác minh bằng code), `010` (neutral đặt giao dịch về 0, suy luận).
- Thẻ sửa: `K-plan-change-004`: ghi rõ kiểm giá phía server chỉ có ở Booking Website.
- Thẻ gỡ, mục bị loại: không có.
- Session đã đọc: 1 (38275697).

Lượt trước:

- Thẻ mới, tổng quát: `K-git-003` (`knowledge/git.md`): đổi chỗ thư mục repo làm hỏng liên kết worktree; `K-claude-code-004` (`knowledge/claude-code.md`): rule Bash làm `run_in_terminal` luôn hỏi quyền; `K-windows-ui-001` (`knowledge/windows-ui.md`): chụp và giữ lớp phủ topmost; `K-ui-automation-001`, `002` (`knowledge/ui-automation.md`): Esc toàn cục, `TextPattern`.
- Thẻ mới, dự án (`documentation/membership/knowledge/`): `K-renewal-009` (ngày thu DD khác RenewalDate), `K-direct-debit-002` (cửa sổ chặn đổi tài khoản), `K-email-003` (số tiền email thất bại lệch 100 lần ở đường token).
- Thẻ sửa: `K-renewal-002`: xác minh lại, thêm luồng đặt ngày 1 và đính chính rằng gia hạn không giữ ngày cũ (nhánh cộng 1 năm là dead code); session dea52c41 đã trả lời ngược lại.
- Thẻ gỡ: không có.
- Mục bị loại: lỗi upgrade lưu gói trước khi thu tiền (YS-12652, chưa xác minh trong lượt này); thay đổi quy trình review (sở thích người dùng).
- Session đã đọc: 3 (ebef3179, dea52c41, eaba88be).

## 2026-12-28

- Thẻ mới, tổng quát: `K-ef-core-001` (`knowledge/ef-core.md`): query trên DbSet không thấy entity mới Add khi chưa SaveChanges.
- Thẻ sửa, thẻ gỡ, mục bị loại: không có.
- Session đã đọc: 1 (1a41b77f).

## 2026-12-25

- Thẻ mới, tổng quát: `K-playwright-003`, `K-playwright-004` (`knowledge/playwright.md`): checkbox Angular Material, profile trình duyệt bị khóa; `K-pytest-001` (`knowledge/pytest.md`): lỗi teardown của fixture báo ERROR.
- Thẻ mới, dự án: `K-uat-testing-004` (`documentation/overview/knowledge/uat-testing.md`): bộ test `tests/uat-web`.
- Thẻ sửa, dự án: `K-uat-testing-002`: thêm Country là trường bắt buộc.
- Thẻ gỡ, mục bị loại: không có.
- Session đã đọc: 2 (995c0e03, f3ba05d4; nội dung gần trùng nhau).

## 2026-12-24

- Thẻ mới, dự án: `K-renewal-008` (`documentation/membership/knowledge/renewal.md`): luồng `CancelSubscription` tắt `AutoRenewal`, khác `CancelMember` và `CancelMemberByChargeId`.
- Thẻ sửa, gỡ: không có.
- Mục bị loại: các phát hiện downgrade, renewal, email trong session đã có thẻ (`K-renewal-004` đến `007`, `K-plan-change-007`); quan sát giao diện booking site UAT chưa kiểm chứng đủ; quy định nhập thẻ là hành vi agent.
- Session đã đọc: 1 (51687135).

## 2026-12-23

- Thẻ mới, tổng quát: `K-playwright-002` (`knowledge/playwright.md`): lưu trang đã render bằng MHTML.
- Thẻ mới, dự án: `K-customer-auth-001` (`documentation/membership/knowledge/customer-auth.md`): lấy id khách từ token; `K-devices-001` (`documentation/ecr-tms-api/knowledge/devices.md`): luật device nằm trong `DeviceRepository`; `K-errors-001` (`documentation/ecr-tms-api/knowledge/errors.md`, `suy luận`): `PersistenceException` làm lỗi trùng khoá ra 500; `K-uat-testing-003` (`documentation/overview/knowledge/uat-testing.md`): `capture.mjs` cần `--url`.
- Thẻ sửa: `K-renewal-002` (`documentation/membership/knowledge/renewal.md`): thêm công thức ngày `RenewalDate`, tăng số lần gặp; `K-email-001` (`documentation/ecr-tms-api/knowledge/email.md`): bằng chứng cũ không còn (email đã chuyển sang Infrastructure, hàm là `AddEmail`), thêm `FromAddress`, `FromName`.
- Thẻ gỡ: không có.
- Mục bị loại: các quan sát chưa kiểm chứng (lỗi Edge khi mở profile, 400 `checkout_not_active_session`, đường dẫn trang quản lý membership); các phát hiện renewal, downgrade, ng-select trong session đã có thẻ; quy định nhập thẻ và hết ngân sách lượt là hành vi agent.
- Session đã đọc: 1 (c86545b8).

## 2026-12-22

- Thẻ sửa, Membership: `K-plan-change-007` (`documentation/Membership/knowledge/plan-change.md`): nâng từ `suy luận` lên `đã xác minh` (đã đọc story YS-12146 phần Email qua Jira và kiểm lại `MembershipStripeService.PlanChange.cs` không có email nào), sửa dòng bằng chứng `:94` thành `:116`/`:130`, tăng số lần gặp.
- Thẻ mới / gỡ: không có. Inbox rỗng; thẻ cũ lỗi thời (`--check`): không.
- Mục bị loại: phần còn lại của session 4a0e540a đã có thẻ (`K-renewal-004`..`007`, `K-email-002`, `K-plan-change-005`, `K-uat-testing-001`, `-002`); chuyện VPN, quy định nhập thẻ thanh toán và việc chuyển công cụ test là hành vi agent hoặc công cụ.
- Session đã đọc: 1 (4a0e540a).

## 2026-12-18

- Thẻ mới, tổng quát (`knowledge/`): `K-playwright-001` (`playwright.md`, file mới): ng-select và mat-select không dùng được `selectOption` của Playwright, phải click mở rồi chọn option; đã xác minh bằng doc chính thức (inbox KI-20261218-001).
- Thẻ mới, overview: `K-uat-testing-002` (`documentation/overview/knowledge/uat-testing.md`): các control của bước Details khi mua membership trên booking site UAT (`formcontrolname`, ng-select cho Title/Country, `confirmEmail` khóa, điều khoản là `mat-checkbox` cuối); đã xác minh trên HTML đã lưu (inbox KI-20261218-001). Tách khỏi `K-uat-testing-001` vì là bước khác của form.
- Mục bị loại: phần còn lại của session đã có thẻ (`K-renewal-004`..`007`, `K-email-002`, `K-plan-change-005`, `-007`, `K-database-001`, `K-uat-testing-001`); script `save-html.mjs` (công cụ của workspace, rõ từ tên file); chuyện VPN, quy định nhập thẻ thanh toán và lỗi selector của agent (công cụ, hành vi agent).
- Thẻ cũ lỗi thời (`--check`): không. Inbox: 2 mục, đã xử lý hết.
- Session đã đọc: 1 (ddd11d14).

## 2026-12-17

- Thẻ mới, tổng quát (`knowledge/`), từ inbox KI-20261217-001..003 (nguồn YS-12596):
  - `K-dotnet-http-001` (`dotnet-http.md`, file mới): HttpClient hết Timeout ném `TaskCanceledException`, không phải `HttpRequestException`; đã xác minh bằng doc chính thức.
  - `K-dotnet-datetime-001` (`dotnet-datetime.md`, file mới): nhãn DST phải tính từ instant UTC; đã xác minh bằng thí nghiệm PowerShell (giờ lặp 01:30 ngày 2026-10-25, Europe/London), nên thẻ ghi thêm kết quả thí nghiệm.
  - `K-aspnet-config-001` (`aspnet-config.md`, file mới): user secrets chỉ nạp khi project có `UserSecretsId`; đã xác minh bằng doc chính thức.
- Thẻ mới, ecr-tms-api (`documentation/ecr-tms-api/knowledge/`, tầng và INDEX mới): `K-email-001` (`email.md`): `AddEmails()` thiếu `SendGrid:ApiKey` hoặc setting `Email`/`Alerts`/`Portal` thì host không khởi động; đã xác minh trên `EmailServiceCollectionExtensions.cs:25-52` và `UserSecretsId` ở csproj dòng 8.
- Mục bị loại: không có. Từ session: không có fact mới (YS-12543 và PR #2305 chưa merge, `K-deployment-config-002` đã phủ chuyện tag deploy UAT, lỗi hook Cursor và chuyện gateway là chuyện công cụ; session 0d538e7b chỉ tóm tắt log task).
- Thẻ cũ lỗi thời (`--check`): không. Inbox: 4 mục, đã xử lý hết.
- Session đã đọc: 2 (38b6eaae, 0d538e7b).

## 2026-12-16

- Thẻ mới, Membership (`documentation/membership/knowledge/`):
  - `K-renewal-004` (`renewal.md`): điều kiện `StripeJob` chọn charge để gia hạn, cấu hình ngày chạy và tắt job; đã xác minh trên code.
  - `K-renewal-005`: `ProcessChargeAsync` bỏ qua charge (không có payment method, price matrix `null`) mà không email, không log lý do.
  - `K-renewal-006`: `CheckPaymentIntentAsync` không lọc joint member đã `Deleted` khi renew thành công.
  - `K-renewal-007`: member hủy auto renew bị `MembershipJob` cho hết hạn, `StripeJob` bỏ qua; downgrade pending vẫn được áp dụng.
  - `K-email-002` (`email.md`): nơi gửi email gia hạn thành công theo từng phương thức thanh toán.
  - `K-plan-change-007` (`plan-change.md`): backend đổi gói không gửi email; suy luận, vì người dùng có nhắc một email sau downgrade chưa rõ nguồn.
  - `K-database-001` (`database.md`, file mới): mã MEMxxxxx là `Members.Code`.
  - `K-testing-003` (`testing.md`): service phụ thuộc `CustomerDbContext` cụ thể và `DateTime` trực tiếp (inbox KI-20261216-002; số đếm lại là 43 file, 216 chỗ).
  - `K-hidden-attribute-002` (`hidden-attribute.md`): hotfix cadw DEP-348 thiếu commit b73afb1c, gọi helper hidden attribute 2 chỗ so với 5 chỗ trên dev (inbox KI-20261216-003).
- Thẻ mới, overview: `K-uat-testing-001` (`documentation/overview/knowledge/uat-testing.md`, file mới): luồng mua membership trên booking site UAT (URL cần packageId, chờ payment option).
- Thẻ sửa, Membership: `K-testing-001` viết lại. Thẻ cũ ghi "chưa có project test" đã sai: origin/dev có `BoApi.Tests` từ commit b2423aad; CI vẫn không chạy test (inbox KI-20261216-001). Bỏ ý về `.editorconfig`/`Directory.Build.props` vì chưa kiểm. `Số lần gặp` lên 2.
- Mục bị loại: chuyện VPN, Pritunl và quy định nhập thẻ test (công cụ, hành vi agent); trạng thái sub-task của story YS-12146 (trạng thái task).
- Thẻ cũ lỗi thời (`--check`): không. Inbox: 3 mục, đã xử lý hết.
- Session đã đọc: 1 (4807374b).
## 2026-12-15 (lượt 2)

- Thẻ mới, Membership: `K-deployment-config-002` (`documentation/membership/knowledge/deployment-config.md`) tag `API-DEPLOY-<CLIENT>-UAT` chỉ lấy zip mới nhất trên S3, phải tag `API-BUILD-UAT` trước mới đưa branch lên UAT; đã xác minh trên `bitbucket-pipelines.yml` và script deploy CADW. Session nói "push tag deploy là lên UAT", chưa đủ: code hiện tại thắng.
- Thẻ sửa, Membership: `K-member-attributes-001` lên `đã xác minh`. `UpdateChargeForCreditPayment` và `UpdateDataRepay` trên code hiện tại không lọc Tesco Clubcard. `Số lần gặp` lên 2.
- Mục bị loại: thay đổi `MemberPlanChanges` pending của YS-12543 (mới ở PR #2305, chưa merge); lỗi thiếu `using` của worker; hook của Cursor lỗi và gateway chặn squash (chuyện công cụ, trạng thái task).
- Thẻ cũ lỗi thời (`--check`): không. Inbox: 1 mục (từ session), đã xử lý.
- Session đã đọc: 2 (7593b962, 0de64512; cùng một hội thoại), bỏ qua 1 session routine.

## 2026-12-15

Lượt chạy tay, theo yêu cầu người dùng. Inbox có 44 mục, rút từ 42 log task Jira (các subagent Claude, codex, codex-work, codex-agent, agy đọc), cộng 2 session.
- Thẻ mới, tầng tổng quát (`knowledge/`): `K-aspnet-jwt-001` (`MapInboundClaims` đổi tên claim JWT, theo doc Microsoft); `K-cors-001` (status 0 Unknown Error có thể là 500 thiếu header CORS, suy luận).
- Thẻ mới, Membership (`documentation/membership/knowledge/`), 22 thẻ:
  - Đã xác minh: `K-logging-001`, `K-deployment-config-001`, `K-email-001`, `K-testing-002`, `K-plan-change-004..006`, `K-delete-member-job-001`, `K-hard-delete-001`, `K-stripe-webhook-002`, `K-main-db-001`, `K-direct-debit-001` (từ session).
  - Suy luận, một phần chưa kiểm trong code: `K-member-attributes-001..002`, `K-renewal-001..003`, `K-stripe-webhook-001`, `K-data-audit-001`, `K-joint-membership-002`, `K-hidden-attribute-001`, `K-plan-change-003`.
- Thẻ mới, Ticketing (`documentation/ticketing/knowledge/`): `K-main-db-001..005`, `K-ef-migration-001..002`, `K-logging-001`, `K-auth-001`, `K-hotfix-branches-001`. `K-main-db-003` và `K-hotfix-branches-001` là suy luận.
- Thẻ mới, Stock (`documentation/stock/knowledge/`): `K-ef-migration-001`, `K-email-001`, `K-file-upload-001`, `K-fob-device-sync-001`, `K-stock-movement-cost-001`, `K-localization-001`, `K-mobile-order-rg-push-001`, `K-stock-replenishment-001`. Hai thẻ cuối là suy luận.
- Thẻ mới, Partner: `K-main-db-001`. Overview: `K-membership-proxy-001`, `K-ef-migration-001` (build thường không biên dịch file migration).
- Thẻ sửa: `K-joint-membership-001`. Thêm ý: downgrade, upgrade và renew đều không gán lại `LeadMember`. `Số lần gặp` lên 2.
- Mục bị loại hoặc đổi:
  - Gỡ 2 mục từ yc-960 và yc-962. Mục yc-960 ghi "`HardDeleteMember` không có transaction" là trạng thái cũ: code hiện tại có transaction với `XACT_ABORT ON`. Thay bằng `K-hard-delete-001` và `K-delete-member-job-001`.
  - Bỏ vế `CalcNewPrice` trả số âm khỏi `K-plan-change-003`, vì hàm này không còn trong `Services`.
  - Mục YT-2559 về `GenOrderNo` được ghi theo code hiện tại (`main.GenOrderNo`), không theo log.
- Thẻ cũ lỗi thời (`--check`): không.
- Session đã đọc: 2 (3a85bcbd, 9d1f82d4).

## 2026-12-14 (lượt 2)

- Thẻ mới (tầng tổng quát): `K-search-001` (`knowledge/search.md`) ripgrep bỏ qua thư mục bị `.gitignore`, nên repo con bị ignore cần search trực tiếp; `K-claude-code-003` (`knowledge/claude-code.md`) điều kiện chạy của scheduled task cục bộ trong app desktop (suy luận, lấy từ kết quả tool, chưa đối chiếu doc).
- Thẻ mới (tầng dự án Membership, `documentation/membership/knowledge/`): `K-plan-change-001` (chỉ lead gửi được yêu cầu đổi gói), `K-plan-change-002` (downgrade chỉ đặt lịch đến kỳ gia hạn, cần `PriceMatrixUpgradeMap` đang hiệu lực), `K-joint-membership-001` (chưa có chức năng đổi lead; charge, thẻ, plan change gắn với Id của lead).
- Thẻ mới (tầng dự án overview, `documentation/overview/knowledge/`): `K-payments-001` (cổng thanh toán theo repo: GlobalPay và ePDQ ở Stock, Opayo ở Ticketing, Shopify chỉ đồng bộ dữ liệu).
- Tất cả thẻ dự án đã đối chiếu với code hiện tại. Thẻ sửa: không. Thẻ gỡ: không. Thẻ cũ lỗi thời (`--check`): không.
- Mục bị loại: không. Không ghi fact: nội dung ticket và trạng thái task (một lần), thay đổi `.gitignore` của repo gốc (đọc thẳng từ file).
- Session đã đọc: 4 (eab3748e, 3dcdb888, 61a41310, 2b7442a5); bỏ qua 1 session của routine.

## 2026-12-14

- Thẻ mới (tầng tổng quát): `K-git-001` (`knowledge/git.md`) stash dùng chung giữa worktree; `K-git-002` (`knowledge/git.md`) `worktree remove` và `branch -d` có kiểm tra an toàn; `K-stripe-001` (`knowledge/stripe.md`) webhook chỉ nhận sự kiện đã đăng ký; `K-stripe-002` (`knowledge/stripe.md`) `charge.refunded` cho hoàn một phần lẫn toàn phần; `K-sql-server-001` (`knowledge/sql-server.md`) unique index lỗi khi đã có dữ liệu trùng; `K-claude-code-002` (`knowledge/claude-code.md`) hook PostToolUse có thể format lại file sau Edit. Bốn thẻ Stripe và SQL là suy luận hoặc tổng quát; hai thẻ git và thẻ claude-code đã đối chiếu.
- Thẻ sửa: không. Thẻ gỡ: không.
- Thẻ mới (tầng dự án Membership, `documentation/membership/knowledge/`): `K-price-matrix-001` (chọn bảng giá theo tập con attribute), `K-refund-001` (chưa có luồng hoàn tiền trong app), `K-refund-002` (đường dẫn webhook charge có thể không khớp controller; cần xác minh lại), `K-gift-aid-001` (unique index GiftAidAllocations chỉ có ở nhánh YC-968), `K-testing-001` (solution không có project test).
- `.gitignore` đã cho phép theo dõi `documentation/*/knowledge/**` (commit `2c87fa8`), nên thư mục knowledge của mọi repo được publish.
- Mục bị loại: không. Bài học về quy trình (gateway, prompt quá dài, ghi đè commit) thuộc `LESSONS`, không ghi ở đây.
- Session đã đọc: 2 (b069d779, 05b00787).

## 2026-12-13

- Thẻ mới: `K-claude-code-001` (`knowledge/claude-code.md`), từ inbox KI-20261213-002: input JSON của hook Stop và cấu trúc transcript JSONL; đối chiếu doc chính thức và script digest đang chạy được.
- Thẻ sửa: không. Thẻ gỡ: không. Mục inbox bị loại: không.
- Session đã đọc: 1 (2acb3edd). Không ghi fact: các việc trong thread làm trên repo khác ngoài workspace, không xác minh được ở đây (giới hạn context nạp sẵn, gateway từ chối `git init`).
