# Knowledge inbox

Hàng đợi do `ai/tools/Add-Knowledge.ps1` ghi; routine `daily-knowledge-distill` xử lý rồi xóa mục đã xong (lịch sử nằm trong git). Không sửa tay.

## KI-20261215-001
- Tier: project; Repo: Membership; Topic: logging
- Fact: LogMiddleware đọc Request.Form với POST JSON sẽ ném lỗi; nhánh catch ghi LogError kèm nguyên request body, nên dữ liệu nhạy cảm (password của ResetPassword) có thể lên log.
- When: Che dữ liệu nhạy cảm trong log, log request body.
- Evidence: `src/Membership/BoApi/BoApi/Middlewares/LogMiddleware.cs:33`, `:44` (đã mở)
- Source: jira rail-1615

## KI-20261215-002
- Tier: project; Repo: Membership; Topic: member-attributes
- Fact: Tesco Clubcard là Attribute loại PaymentType (PaymentOption TescoClubcard); price matrix thường có cả Clubcard lẫn Card/DD. Code chọn dòng AMM payment mà không lọc PaymentOption != TescoClubcard có thể ghi đè dòng Tesco, sinh 2 AMM trùng AttributeId.
- When: Đổi payment type, AMM trùng, member thiếu AMM Tesco Clubcard.
- Evidence: `src/Membership/BoApi/Common/Constant/EnumHelper.cs:1577`, `src/Membership/BoApi/Services/Implement/MembershipMemberService.cs:3177`; phần UpdateChargeForCreditPayment/UpdateDataRepay chưa lọc là unverified
- Source: jira YS-12543

## KI-20261215-003
- Tier: project; Repo: Membership; Topic: member-attributes
- Fact: AttributeMemberMaps là bản chụp price matrix lúc mua; upgrade xóa mềm rồi tạo lại; UpdatePriceMatrix không đồng bộ AMM của member đã mua. Member nối package chỉ qua MemberCharges.PriceMatrixId -> PackagePriceMatrixMaps -> Packages.
- When: Member thiếu hoặc sai attribute, query member theo package.
- Evidence: unverified: log YS-12543
- Source: jira YS-12543

## KI-20261215-004
- Tier: project; Repo: Membership; Topic: renewal
- Fact: Đổi payment type khi renewal ghi AMM payment và Members.AutoRenewal ngay lúc tạo hoặc đổi charge, không hoàn tác khi thanh toán thất bại; StripeJob auto renewal copy PriceMatrixId cũ và không sửa AMM, nên AMM có thể lệch price matrix của charge.
- When: AMM lệch charge, đổi Card sang DD khi renewal.
- Evidence: unverified: log YS-12543
- Source: jira YS-12543

## KI-20261215-005
- Tier: project; Repo: Membership; Topic: stripe-webhook
- Fact: payment_intent.payment_failed -> HandleFailed -> CancelMembership revert charge, ngày, guest pass theo OldMemberInfo nhưng không revert AMM và AutoRenewal; checkout.session.expired chỉ xử lý Purchase; webhook xử lý trễ WebhookDelaySeconds (mặc định 120s).
- When: Sửa xử lý thanh toán thất bại hoặc bỏ dở, repay.
- Evidence: unverified: log YS-12543
- Source: jira YS-12543

## KI-20261215-006
- Tier: project; Repo: Membership; Topic: data-audit
- Fact: CreatedBy của member migrate bắt đầu bằng Spindog Data Migration, nhiều member migrate không có MemberCharges; CreatedBy NULL là tạo qua BoApi; charge do job tạo có CreatedBy rỗng; UpdatedBy của AMM thường không cập nhật.
- When: Điều tra nguồn dữ liệu member hoặc charge.
- Evidence: unverified: kết quả SELECT trong log YS-12543
- Source: jira YS-12543

## KI-20261215-007
- Tier: project; Repo: Membership; Topic: deployment-config
- Fact: Pipeline xóa appsettings.json khỏi bản publish, nên key cấu hình mới phải thêm tay vào config từng server.
- When: Thêm key cấu hình mới, tính năng chạy local nhưng không chạy trên UAT.
- Evidence: unverified: log ys-12529 (bitbucket-pipelines.yml:32)
- Source: jira ys-12529

## KI-20261215-008
- Tier: project; Repo: Membership; Topic: email
- Fact: SendDirectDebitUpdatedEmailAsync ném lỗi khi thiếu SendMailConfiguration:DirectDebitNoticeWorkingDays; DirectDebitChangeService chỉ log lỗi, không ghi MailingLogs.
- When: Không nhận email sau khi đổi Direct Debit.
- Evidence: unverified: log ys-12529
- Source: jira ys-12529

## KI-20261215-009
- Tier: project; Repo: Membership; Topic: renewal
- Fact: RenewalDate tính ở HandleMemberData bằng MemberHelper.GetRenewalDate(memberCharge.ValidTo) cho mọi action; nhánh Renew trong MemberSuccessHandler là dead code vì handler chỉ gọi với Purchase.
- When: Bug RenewalDate hoặc ExpiryDate khi renew.
- Evidence: unverified: log ys-12503
- Source: jira ys-12503

## KI-20261215-010
- Tier: project; Repo: Membership; Topic: joint-membership
- Fact: BO UpgradeMembership -> UpdateMemberForStripe chỉ tạo joint member khi CustomerInfo có hơn 1 phần tử và phần tử sau có MemberId rỗng; member mới nhận JointMemberId = lead.
- When: Upgrade individual lên joint qua BO, joint member thiếu sau thanh toán.
- Evidence: unverified: log ys-12488
- Source: jira ys-12488

## KI-20261215-011
- Tier: project; Repo: Membership; Topic: hidden-attribute
- Fact: CreateMembershipAttributeMemberMapWithHiddenAttribute không gán MemberId; thêm thẳng vào AttributeMemberMaps (UpdateMemberForStripe) sẽ có MemberId rỗng, lỗi FK, HTTP 500 khi package có HiddenAttributeIds. Cần xem code đã sửa chưa.
- When: Upgrade bị 500, package có hidden attribute.
- Evidence: unverified: log ys-12501
- Source: jira ys-12501

## KI-20261215-012
- Tier: project; Repo: Membership; Topic: plan-change
- Fact: Giới hạn một pending plan change chỉ kiểm trong code, không có unique index; HardDeleteMember phải xóa MemberPlanChanges và MemberPlanChangeDetails; CalcNewPrice trả số âm cho downgrade; Stripe thu theo BalancePrice còn UpdateMemberForStripe tự tính số tiền nên có thể lệch.
- When: Sửa luồng đổi gói, giá upgrade, xóa member.
- Evidence: unverified: log ys-12383
- Source: jira ys-12383

## KI-20261215-015
- Tier: project; Repo: Membership; Topic: testing
- Fact: CustomerDbContext.SaveChanges() luôn đặt CreatedDate = now; seed dữ liệu có ngày cũ trong test thì gọi SaveChanges(true).
- When: Test cần lùi ngày tạo.
- Evidence: unverified: log yc-962 (test pass sau khi đổi)
- Source: jira yc-962

## KI-20261215-016
- Tier: project; Repo: Membership; Topic: plan-change
- Fact: ValidateUpgradePrice và ValidatePaidTotal so số tiền client gửi với giá server tính, lệch thì PlanChangePriceMismatch; CalcNewPriceforUpgrade chỉ dùng để báo giá.
- When: Nâng cấp gói, số tiền từ client, PaidTotal.
- Evidence: unverified: log yc-966 (MembershipMemberService.PlanChange.cs)
- Source: jira yc-966

## KI-20261215-017
- Tier: project; Repo: Membership; Topic: renewal
- Fact: Gia hạn bằng thẻ trừ tiền theo PaidTotal từ client có chủ ý (hỗ trợ voucher Tesco), completeMembership kiểm lại tổng.
- When: Review bảo mật giá gia hạn, voucher.
- Evidence: unverified: log yc-964 (quyết định trên ticket)
- Source: jira yc-964

## KI-20261215-018
- Tier: project; Repo: Membership; Topic: delete-member-job
- Fact: DeleteMemberJob chỉ chọn lead tạo cách đây 1-7 ngày, AccountStatus Inactive, không billing, không part payment (OnHold là POA chưa trả nên bị loại có chủ ý), rồi gọi HardDeleteMember với kiểm tra hợp lệ bị tắt; nới điều kiện có thể xóa nhầm thành viên cũ.
- When: Sửa DeleteMemberJob, member bị xóa nhầm, POA, OnHold.
- Evidence: `src/Membership/BoApi/Services/Jobs/MembershipJob.cs:563` (codex đã mở)
- Source: jira YS-12560, yc-962

## KI-20261215-019
- Tier: project; Repo: Membership; Topic: hard-delete
- Fact: HardDeleteMember xóa member chính, joint member và dữ liệu liên quan trong một transaction có XACT_ABORT ON, lỗi ở câu SQL nào cũng rollback cả thao tác (log yc-960 ghi không có transaction là trạng thái cũ). Thêm bảng cần xóa thì giữ trong transaction và rà FK.
- When: Sửa xóa cứng member, joint member, bảng mới có FK tới Members.
- Evidence: `src/Membership/BoApi/Services/Implement/MembershipMemberService.cs:3763` (codex đã mở)
- Source: jira YS-12560

## KI-20261215-020
- Tier: project; Repo: Membership; Topic: plan-change
- Fact: MemberPlanChangeJob áp dụng plan change Pending khi LeadMember.ExpiryDate đã trước ngày UTC hiện tại; khi áp dụng dựng lại attribute map từ gói đích và hidden attribute, dùng chung helper với các luồng khác.
- When: Lịch áp dụng đổi gói, attribute sau khi đổi plan.
- Evidence: `src/Membership/BoApi/Services/Jobs/MemberPlanChangeJob.cs:60`, `:235` (codex đã mở)
- Source: jira YS-12386

## KI-20261215-021
- Tier: project; Repo: Membership; Topic: stripe-webhook
- Fact: Khi thanh toán thất bại, webhook đặt member OnHold, charge inactive, transaction Pending; HandleFailure chỉ hoàn trạng thái cho renewal, upgrade thất bại không có rollback tương ứng nên member còn hạn có thể kẹt OnHold.
- When: Member còn hạn bị OnHold sau upgrade thất bại.
- Evidence: `src/Membership/BoApi/Services/Implement/MembershipWebhookService.cs:495`, `src/Membership/BoApi/Services/Implement/MembershipStripeService.cs:3433` (codex đã mở)
- Source: jira YS-12531

## KI-20261215-022
- Tier: project; Repo: Membership; Topic: plan-change
- Fact: PriceMatrixUpgradeMaps quyết định gói đích được phép; chiều Upgrade/Downgrade/Neutral phân loại riêng theo giá niêm yết quy về năm (GetAnnualisedPrice: Monthly nhân 12 rồi so với Annual).
- When: Hiển thị hoặc submit đổi gói, xác định upgrade hay downgrade.
- Evidence: `src/Membership/BoApi/Services/Helper/PlanChangeEligibility.cs:44`, `src/Membership/BoApi/Services/Implement/MembershipPackageService.cs:679` (codex đã mở)
- Source: jira YS-12381

## KI-20261215-023
- Tier: project; Repo: Membership; Topic: main-db
- Fact: Membership chỉ còn 2 truy vấn SQL trực tiếp sang Main DB qua ConnectionStrings:MainConnection: GetListStartingPackage đọc [main].SaleChannels, GetBranchName đọc [main].[Branches] (truyền Guid? thẳng vào AddWithValue nên lỗi thiếu @BranchId khi null). MembershipLocalizationService chỉ ghi Localizations của Membership, đã bỏ sync sang Ticketing/Stock. Migration cũ Add_MemberActivities_Report vẫn dùng TicketingConnection chèn vào bảng tickets đã chuyển sang Main.
- When: API StartingPackages hoặc GetMemberActivitiesByMemberId lỗi, cấu hình MainConnection, chạy migration trên DB mới.
- Evidence: `src/Membership/BoApi/Services/Implement/MembershipPackageService.cs:756`, `src/Membership/BoApi/Services/Implement/MembershipMemberService.cs:3132`, `src/Membership/BoApi/Entities/Migrations/CustomerDb/20230427032338_Add_MemberActivities_Report.cs:11` (agy đã mở)
- Source: jira yt-2615
