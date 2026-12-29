# Jira task logs

Mỗi Jira task xử lý trong workspace có một thư mục `documentation/jira-tasks/jt-<Repo>/<key-viet-thuong>/` (`<Repo>` = `Membership`, `Ticketing` hoặc `Stock`, chia theo repo như `worktree/wt-<Repo>/` nhưng dùng tiền tố `jt-`) ghi lại luồng thực hiện theo thứ tự: intake Jira → research code → đề xuất → sửa code → kiểm chứng → review/bàn giao.

Quy trình bắt buộc nằm ở skill [`jira-task`](../../ai/skills/jira-task/SKILL.md). Bắt đầu task mới bằng `pwsh -NoProfile -File ai/tools/Start-JiraTask.ps1` và cập nhật ở cuối mốc bằng `pwsh -NoProfile -File ai/tools/Finish-Task.ps1`. Cột `Status` giữ ngắn gọn (tối đa 120 ký tự; chi tiết xem trong `log.md`).

```text
documentation/jira-tasks/jt-<Repo>/<key>/
  log.md                  # nhật ký theo bước, append-only
  research/<nn>-<slug>.md # trace/research dài (tuỳ chọn)
  evidence/<nn>-<slug>.*  # log build/test, patch (tuỳ chọn)
```

Task lớn nhiều workstream vẫn dùng `documentation/engineering-director/<slug>/` và link từ `log.md`.

## Đang theo dõi

| Key | Tiêu đề | Status | Log |
| --- | --- | --- | --- |
| HW-1 | Haff shell: thay đổi theo key HW-1 | menu Start: da sua, merge main o may, chua push | [log](jt-Haff-Window/hw-1/log.md) |
| HW-2 | Cau hinh ghim, an/hien thanh tren va duoi, muc pin | da merge main o may, chua push | [log](jt-Haff-Window/hw-2/log.md) |
| YS-12530 | FE - Show Direct Debit details and allow members to change their bank account | Comment 119902: need RenewalDate/ValidTo of UAT member to explain date | [log](jt-Membership/ys-12530/log.md) |
| YS-12658 | Job creating 2 active digital card records | PR pending | [log](jt-Membership/ys-12658/log.md) |
| YS-12652 | BE - Support downgrade data in UpgradeMembership API | PR 2322 (e4ed592d), Code Review | [log](jt-Membership/ys-12652/log.md) |
| YS-12650 | BE - Get and cancel current downgrade for user | PR created, waiting review | [log](jt-Membership/ys-12650/log.md) |
| YS-12636 | BE - Send a downgrade email | PR #2316 created into dev; waiting for user review | [log](jt-Membership/ys-12636/log.md) |
| YS-12599 | BE - Google Authenticator setup, change, recovery codes and reset | PR pending | [log](jt-ecr-tms-api/ys-12599/log.md) |
| YS-12595 | Sign in with password and Google Authenticator code | PR #22 pending (skip code check until YS-12599) | [log](jt-ecr-tms-api/ys-12595/log.md) |
| YS-12592 | Add CSharpier config to dev | PR #7 open | [log](jt-ecr-tms-api/ys-12592/log.md) |
| YS-12600 | Admins: first admin script, invite and remove | PR 35 open; CodeRabbit: token in query | [log](jt-ecr-tms-api/ys-12600/log.md) |
| YS-12596 | Send emails through SendGrid | Merged dev into PR 10 refactor branch | [log](jt-ecr-tms-api/ys-12596/log.md) |
| YS-12591 | ECR TMS API and admin portal (phase 1) | mới tạo log, chưa làm gì | [log](jt-ecr-tms-api/ys-12591/log.md) |
| YS-12472 | Ability to swap the primary account holder | mới tạo log, chưa làm gì | [log](jt-Membership/ys-12472/log.md) |
| YC-969 | Resolve the renewal price matrix by exact attribute match, deterministically | PR #2304 created into dev, Jira Code Review; tests skipped by request | [log](jt-Membership/yc-969/log.md) |
| YC-970 | [H-5] Stop ChangeOnHoldMembership cancelling Pay on Arrival members | mới tạo log, chưa làm gì | [log](jt-Membership/yc-970/log.md) |
| YC-968 | Gift Aid allocation compliance fixes | PR #2300 open into dev | [log](jt-Membership/yc-968/log.md) |
| YC-966 | Compute self-service upgrade price on the server | PR #2299 open into dev | [log](jt-Membership/yc-966/log.md) |
| YC-964 | [CR-3] Card renewal endpoints charge the card, then fail before recording the payment | PR #2294 updated (51840734); CI Sonar token issue, UAT pending | [log](jt-Membership/yc-964/log.md) |
| YC-962 | Release blocker: dev DeleteMemberJob deletes unpaid POA purchases (CR-1) | Regression test added (14 pass); UAT and env log check pending | [log](jt-Membership/yc-962/log.md) |
| DEP-360 | TFW Live BO hotfix - mobile adjustments still use pack cost | Analysed: mobile adj/count cost comes from device payload; BO hotfix cannot change it | [log](jt-Stock/dep-360/log.md) |
| YS-12386 | BE: Create a MemberPlanChangeJob that runs daily | PR pending | [log](jt-Membership/ys-12386/log.md) |
| YS-12383 | API: Defer Downgrade Plan Changes Until Renewal | PR pending | [log](jt-Membership/ys-12383/log.md) |
| YT-2617 | BE - API returns 500 on AvailableTickets when creating booking in Partner Portal | PR pending | [log](jt-Partner/yt-2617/log.md) |
| YT-2616 | BE - Update the store procedures to use the correct database | PR pending (#19348 -> dev-generic-ticket); pushed MainSynonymSql move; worktrees cleaned | [log](jt-Ticketing/yt-2616/log.md) |
| DEP-348 | Cadw Pre-live Deployment BO HF xx/xx/2026 | PR #19345 pending vào hotfix/cadw/DEP-348 (Ticketing) | [log](jt-Ticketing/dep-348/log.md) |
| YS-12381 | BE - Support upgrade and downgrade plan changes | PR #2289 chờ review | [log](jt-Membership/ys-12381/log.md) |
| YC-960 | Change DeleteMemberJob scope | PR #2285 pending vào hotfix/cadw/YC-960 | [log](jt-Membership/yc-960/log.md) |
| YT-2615 | BE - API returns 500 on membership homepage | PR #2284 pending; dòng MainConnection chờ người dùng commit | [log](jt-Membership/yt-2615/log.md) |
| YS-12529 | BE - Create new email trigger and template for DD update | Investigating UAT: confirmation email not received | [log](jt-Membership/ys-12529/log.md) |
| YT-2610 | Remove some common tables out of main database | mới tạo log, chưa làm gì | [log](jt-Ticketing/yt-2610/log.md) |
| YS-12380 | Create customer.MemberPlanChangeDetail table | PR #2282 chờ review | [log](jt-Membership/ys-12380/log.md) |
| YS-12379 | Create customer.MemberPlanChange table | PR #2282 chờ review | [log](jt-Membership/ys-12379/log.md) |
| YS-12544 | Mem: Renewal job failing to update joint member attributes / autorenewal flag | PR #2281 pending vào dev (99d54046), build OK, test 7/7 | [log](jt-Membership/YS-12544/log.md) |
| YS-12561 | Cadw - Tesco Voucher redemption page is not showing on gift packages | Proposed: nguyên nhân ở FE website; chờ chuyển repo FE | [log](jt-Membership/YS-12561/log.md) |
| YS-12560 | Cadw - Missing imported members | PR #2287 pending | [log](jt-Membership/YS-12560/log.md) |
| YT-2559 | Main Database: Structure scope | Implementing: đã áp 14 migration CADW-MAIN, PR #19259; chia 3 nhóm [A](jt-Ticketing/yt-2559/subtasks/A-code-fixes.md)/[B](jt-Ticketing/yt-2559/subtasks/B-migration-data.md)/[C](jt-Ticketing/yt-2559/subtasks/C-testing.md) | [log](jt-Ticketing/yt-2559/log.md) |
| YS-12552 | Upgrade membership to .NET 10 | In progress: đã nâng package, khôi phục DI Startup.cs, chờ chốt phần sửa code | [log](jt-Membership/ys-12552/log.md) |
| YS-12543 | Mem: Members missing attribute that are assigned to the package | PR pending | [log](jt-Membership/ys-12543/log.md) |
| YT-2558 | Introduction of Main Database | Intake: mới đọc Jira, chờ người dùng nêu yêu cầu | [log](jt-Ticketing/yt-2558/log.md) |
| YT-2572 | FE BO - Update PromoCodes module to support PromoCodeScopes | Researching: chưa làm theo Jira | [log](jt-Ticketing/yt-2572/log.md) |
| YS-12488 | Upgrade to joint membership through back office | Researching | [log](jt-Membership/ys-12488/log.md) |
| YS-12503 | MEM: Renewing an expired membership through FE sets wrong renewal date | Researching | [log](jt-Membership/ys-12503/log.md) |
| YS-12501 | FE - Do not update lead member on upgrade BO | Proposed | [log](jt-Membership/ys-12501/log.md) |
| YS-12531 | FE - Handle the return from the Direct Debit update | Researching: BE không set OnHold; chờ xác minh DB UAT | [log](jt-Membership/ys-12531/log.md) |
| RAIL-1576 | Create New Stock Loss Movement Types (FOB / LOB / Destock) | Proposed: chờ làm rõ AC "session details" | [log](jt-Stock/rail-1576/log.md) |
| RAIL-1615 | Remove Auth from SeriLog (mask password Login/Reset Password) | Proposed: chờ chọn repo/sub-task và xác nhận phạm vi mask | [log](jt-Ticketing/rail-1615/log.md) |
| RAIL-1512 | Product question to appear each time product added to the basket | Researching: chờ làm rõ repo/luồng sync | [log](jt-Stock/rail-1512/log.md) |
| RAIL-1628 | FE - Update module to support edit, delete, add | Blocked Bước 2: không có repo FE; BE không tự đổi DisplayType | [log](jt-Stock/rail-1628/log.md) |
| RAIL-1629 | BE - Download existing keys and re-import | Proposed: PR #19237/#19241 đã merge; chờ chốt xử lý Active=false/case | [log](jt-Stock/rail-1629/log.md) |
| RAIL-1631 | Saved order send order file | Researching: ConfirmOrderMobile đẩy SFTP; chưa trace đường Save | [log](jt-Stock/rail-1631/log.md) |
| DEP-331 | GWR PRELIVE Deployment BO 1.43.0 - 09/11/2026 | Researching: nghi Database.Migrate lỗi bị nuốt thiếu cột OfferDiscountDetailId | [log](jt-Stock/dep-331/log.md) |
| DEP-337 | TFW Prelive Deployment BO 1.44 13/11/2026 | Researching: email ASO dùng `\|\|` thay vì `&&`; chờ chốt nghiệp vụ | [log](jt-Stock/dep-337/log.md) |
| DEP-343 | GWR PRELIVE Deployment BO 1.44.0 - 13/11/2026 | Researching: UploadFile nghi do nâng AWSSDK.S3/net10; chờ log runtime | [log](jt-Stock/dep-343/log.md) |
| DEP-323 | ONTC Live Hotfix Deployment BO 12/11/2026 | Researching: chờ chỉ đạo và serial/stock location từ Will | [log](jt-Stock/dep-323/log.md) |

## Lưu trữ (Done / đã tổng hợp vào docs)

| Key | Tiêu đề | Status | Tài liệu |
| --- | --- | --- | --- |
| YT-2597 | (task có trước khi có thư mục này) | Xem index riêng | [engineering-director/yt-2597](../engineering-director/yt-2597/index.md) |
| DEP-308 | Cadw Pre-live HF deployment 07/10/2026 | Done / xem docs tổng hợp (cmt 118028 PR #2259, cmt 118237) | [index](../engineering-director/dep-308/index.md) · [docs](../membership/jira-dep-308.md) |
| YS-12474 | BE - Do not create two digital card records when adding card to Android wallet | Done | [docs](../membership/jira-ys-12474.md) |
| RAIL-1099 | Found lots of unwanted tables in Customer Databases in AWC UAT | Done | [docs](../stock/jira-rail-1099.md) |
| DEP-317 | DD upgrade through BO email incorrect | PR pending | [docs](../membership/jira-dep-317.md) |
| YS-10146 | Product Menu: The same product has been added 3 times | PR pending | [docs](../ticketing/jira-ys-10146.md) |
| YS-9720 | Refund e-receipts incorrectly showing negative value for Discounts | PR pending (push dưới YSTEMP-9720) | [docs](../stock/jira-ys-9720.md) |
| RAIL-1529 | stock level import change (validate Min <= Standard <= Max) | PR pending | [docs](../stock/jira-rail-1529.md) |
| YC-804 | BE - Member Charge Updated By not updating after Package Upgrade | Done | [docs](../membership/jira-yc-804.md) |
| YS-11253 | Schedule type "Product Duration" not displaying time-slots via BO | PR pending | [docs](../ticketing/jira-ys-11253.md) |
| DEP-319 | BE - Set the member attributes for the joint membership via upgrade | Done | [docs](../membership/jira-dep-319.md) |
| YS-12502 | BE - The upgraded email displays wrong package information | PR pending | [docs](../membership/jira-ys-12502.md) |
| YC-957 | BE - Improve the card status job | Deployed UAT, job Succeeded; chờ trả lời comment | [docs](../membership/jira-yc-957.md) |
| YT-2610 (cũ) | Remove some common tables out of main database | Verifying (bản cũ trên YT-2559_clean-up) | [docs](../ticketing/jira-yt-2610.md) |
| RAIL-1591 | BE: Update FOB count to create StockMovementHistories (FOBLoss = 21) | Done | [docs](../stock/jira-rail-1591.md) |
| RAIL-1590 | BE: Add enums for FOBLoss, LOBLoss and DestockLoss | Done | [docs](../stock/jira-rail-1590.md) |
| RAIL-1593 | BE: Update Destock count to create StockMovementHistories (DestockLoss = 23) | Proposed sau PR #19199 (comment 118349) | [docs](../stock/jira-rail-1593.md) |
| DEP-322 | ONTC Pre Live Hotfix Deployment BO 27/10/2026 | Verifying: sync DB lỗi DepartureStockLocationMaps (comment 118394) | [docs](../stock/jira-dep-322.md) |
| RAIL-1594 | BE: Create new DepartureStockLocationMaps table | Done | [docs](../stock/jira-rail-1594.md) |
| YS-12509 | MEM: Joint member remains active when payment is not completed | Pushed, chờ tạo PR vào dev | [docs](../membership/jira-ys-12509.md) |
| RAIL-1617 | BE - Mask password in Serilog for Login/Reset Password (BO Ticketing) | Done | [docs](../ticketing/jira-rail-1617.md) |
| RAIL-1620 | BE - Mask password in Serilog for Login/Reset Password (BW) | Done | [docs](../ticketing/jira-rail-1620.md) |
| YS-12481 | MEM: Ability to update DD details | PR pending (YS-12533 #2251, YS-12532 #2252 đã merge; YS-12527/12528 chờ PR) | [docs](../membership/jira-ys-12481.md) |
| YS-12540 | BE - Store last 4 card digits of direct debit card | PR #2262 pending vào dev | [docs](../membership/jira-ys-12540.md) |
| RAIL-1627 | BE - Create a CRUD API for localisations | PR #19230 đã merge; PR #19270 (Active=true) chờ review | [docs](../stock/jira-rail-1627.md) |
| YS-12532 | BE - Return Direct Debit data for each memberCharge | PR #2266 pending vào dev (46 test pass) | [docs](../membership/jira-ys-12532.md) |
| YS-12546 | BE - Email link to re-enter payment details redirects to wrong page | PR #2270 pending vào dev (13 test pass) | [docs](../membership/jira-ys-12546.md) |
| YS-12545 | BE - Set default language as EN if null when generating wallet pass | PR #2263 (dev) & #2264 (hotfix) pending (23/23 pass) | [docs](../membership/jira-ys-12545.md) |
| YS-12529 (cũ) | BE - Create new email trigger and template for DD update | PR #2275 in review (41/41 test pass) | [docs](../membership/jira-ys-12529.md) |
| YS-12213 | Mem: Trigger package updates to Digital Wallet member cards | PR #2269 pending vào dev (10 test pass) | [docs](../membership/jira-ys-12213.md) |
| YT-2609 | Applying the logic to sync data flow from main DB to transaction DB | Implementing: đã sinh migration, chờ cập nhật danh sách bảng sync | [docs](../ticketing/jira-yt-2609.md) |
| YS-12552 (cũ) | Upgrade membership to .NET 10 (docs cũ trước 2026-11-26) | Đã chuyển sang log mới ở bảng trên | [docs](../membership/jira-ys-12552.md) |
| YT-2612 | BE - API returns 500 after creating Promo Code | Researching: PromoCodeScope null; chờ chọn phương án | [docs](../ticketing/jira-yt-2612.md) |
| RAIL-1684 | BE - Maintain audit columns across Language APIs | PR #19286 đã merge; PR #19289 (migration TransactionDb) chờ review | [docs](../stock/jira-rail-1684.md) |
