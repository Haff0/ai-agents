# Knowledge index: kiến thức dự án Membership

<!-- generated-by: ai/tools/Get-KnowledgeCandidates.py --write-index; không sửa tay -->

Mỗi thẻ một dòng: chỉ mở file chủ đề của thẻ liên quan đến việc đang làm.

## [customer-auth](customer-auth.md)

- `K-customer-auth-001` Lấy id khách từ token, không từ header X-User-Name: Thêm endpoint website cần biết khách đang đăng nhập, dùng `AuthorizeV2`, rà lỗi IDOR.

## [data-audit](data-audit.md)

- `K-data-audit-001` Đọc cột audit để biết nguồn tạo member và charge: Điều tra nguồn dữ liệu member hoặc charge. _(suy luận)_

## [database](database.md)

- `K-database-001` Mã membership MEMxxxxx nằm ở cột Members.Code: Tra member theo mã MEM trong DB, viết query điều tra membership.

## [delete-member-job](delete-member-job.md)

- `K-delete-member-job-001` Phạm vi DeleteMemberJob: Sửa DeleteMemberJob, member bị xóa nhầm, POA, OnHold.

## [deployment-config](deployment-config.md)

- `K-deployment-config-001` Key appsettings mới không tự lên server: Thêm key cấu hình mới, tính năng chạy local nhưng không chạy trên UAT.
- `K-deployment-config-002` Tag deploy UAT lấy zip mới nhất trên S3, không build branch: Đưa branch hoặc PR lên UAT để test, UAT vẫn chạy code cũ sau khi push tag deploy.

## [direct-debit](direct-debit.md)

- `K-direct-debit-001` Đổi DD là tạo payment method mới, không chuyển mandate: đổi phương thức DD, đổi lead của nhóm đang trả DD, mandate cũ còn hiệu lực.
- `K-direct-debit-002` Cửa sổ chặn đổi tài khoản DD quanh ngày thu: Member không đổi được bank details, kiểm ngày được đổi lại, đọc config lịch thu trên UAT.
- `K-direct-debit-003` Device sync trả transaction Pending kèm cờ chờ Direct Debit: Lọc transaction Pending, device sync, till thu tiền hai lần, Direct Debit đang processing.
- `K-direct-debit-004` StripeJob bật cờ chờ Direct Debit cho mọi phương thức: Đọc hoặc lọc theo cờ `AwaitingDirectDebitClearance`, auto renewal bằng thẻ đang chờ kết quả.

## [email](email.md)

- `K-email-001` Email xác nhận đổi DD lỗi khi thiếu cấu hình: Không nhận email sau khi đổi Direct Debit.
- `K-email-002` Email gia hạn thành công gửi ở nơi khác nhau theo phương thức: Không nhận email renew, tìm nơi gửi email gia hạn.
- `K-email-003` Email thanh toán DD thất bại lệch đơn vị số tiền theo đường gọi: Đổi hoặc test email thanh toán Direct Debit thất bại, số tiền trong email sai.

## [gift-aid](gift-aid.md)

- `K-gift-aid-001` Unique index GiftAidAllocations chỉ có ở nhánh YC-968: deploy migration Gift Aid, hoặc review PR #2300.

## [hard-delete](hard-delete.md)

- `K-hard-delete-001` HardDeleteMember chạy trong một transaction: Sửa xóa cứng member, joint member, bảng mới có FK tới Members.

## [hidden-attribute](hidden-attribute.md)

- `K-hidden-attribute-001` Map hidden attribute thêm thẳng vào DbSet cần MemberId: Upgrade bị 500, package có hidden attribute. _(suy luận)_
- `K-hidden-attribute-002` Hotfix cadw DEP-348 thiếu hidden attribute ở nhiều luồng: Member tạo từ BO thiếu hidden attribute trên Pre/prelive, so sánh hotfix cadw với dev.

## [joint-membership](joint-membership.md)

- `K-joint-membership-001` Chưa có chức năng đổi lead; mọi thứ gắn với Id của lead: đổi primary account holder, swap lead, tách hoặc hạ cấp joint membership, tìm lead của một nhóm.
- `K-joint-membership-002` BO upgrade chỉ tạo joint member khi payload có member phụ: Upgrade individual lên joint qua BO, joint member thiếu sau thanh toán. _(suy luận)_

## [logging](logging.md)

- `K-logging-001` LogMiddleware có thể ghi nguyên request body: Che dữ liệu nhạy cảm trong log, log request body.

## [main-db](main-db.md)

- `K-main-db-001` Membership đọc SaleChannels/Branches từ Main DB: API StartingPackages hoặc GetMemberActivitiesByMemberId lỗi, cấu hình MainConnection, chạy migration trên DB mới.

## [member-attributes](member-attributes.md)

- `K-member-attributes-001` Tesco Clubcard là attribute PaymentType, phải lọc khi đổi payment type: Đổi payment type, AMM trùng, member thiếu AMM Tesco Clubcard.
- `K-member-attributes-002` AttributeMemberMaps là bản chụp lúc mua: Member thiếu hoặc sai attribute, query member theo package. _(suy luận)_

## [plan-change](plan-change.md)

- `K-plan-change-001` Chỉ lead mới gửi được yêu cầu đổi gói: cho secondary member tự downgrade, đổi luật ai được đổi gói, gặp lỗi `PlanChangeLeadMemberRequired`.
- `K-plan-change-002` Downgrade chỉ được đặt lịch đến kỳ gia hạn: làm downgrade hoặc upgrade membership, điều tra vì sao đổi gói bị từ chối hay chưa áp dụng.
- `K-plan-change-003` Pending plan change chỉ kiểm trong code; số tiền upgrade có thể lệch: Sửa luồng đổi gói, giá upgrade, xóa member. _(suy luận)_
- `K-plan-change-004` Kiểm giá upgrade phía server: Nâng cấp gói, số tiền từ client, PaidTotal.
- `K-plan-change-005` MemberPlanChangeJob áp dụng thay đổi sau ngày hết hạn: Lịch áp dụng đổi gói, attribute sau khi đổi plan.
- `K-plan-change-006` Được phép đổi gói tách khỏi chiều thay đổi giá: Hiển thị hoặc submit đổi gói, xác định upgrade hay downgrade.
- `K-plan-change-007` Backend đổi gói không gửi email nào: QA hỏi email downgrade hay upgrade, thiếu email xác nhận đổi gói.
- `K-plan-change-008` UpgradeMembership của Back Office xử lý cả ba chiều đổi gói: đổi gói từ Back Office, FE gọi `UpgradeMembership`, QA hỏi đổi gói ngang giá.
- `K-plan-change-009` Upgrade qua Back Office thiếu các bước bảo vệ của Booking Website: upgrade qua Back Office, thu tiền lỗi, so Back Office với Booking Website.
- `K-plan-change-010` Neutral đặt giao dịch về 0 và Success: đổi gói ngang giá khi còn khoản chưa trả. _(suy luận)_

## [price-matrix](price-matrix.md)

- `K-price-matrix-001` Chọn bảng giá theo tập con attribute: sửa logic giá, hoặc điều tra vì sao một thành viên bị tính sai giá hay email nhắc không khớp số tiền charge.

## [refund](refund.md)

- `K-refund-001` Membership chưa có luồng hoàn tiền trong app: thiết kế hoàn tiền hoặc đảo phân bổ Gift Aid cho membership.
- `K-refund-002` Đường dẫn webhook charge có thể không khớp controller: trước khi deploy phần xử lý hoàn tiền qua webhook, hoặc khi sự kiện Stripe của membership không chạy. _(Cần xác minh lại)_

## [renewal](renewal.md)

- `K-renewal-001` Đổi payment type khi renewal ghi AMM ngay, không hoàn tác: AMM lệch charge, đổi Card sang DD khi renewal. _(suy luận)_
- `K-renewal-002` RenewalDate tính ở HandleMemberData: Bug RenewalDate hoặc ExpiryDate khi renew; RenewalDate lệch ExpiryDate, renewal chạy trước khi downgrade áp dụng; member có ngày renewal khác nhau (ngày 1 hay ngày theo config).
- `K-renewal-003` Gia hạn bằng thẻ trừ theo PaidTotal của client có chủ ý: Review bảo mật giá gia hạn, voucher. _(suy luận)_
- `K-renewal-004` StripeJob chọn charge theo AutoRenewal, RenewalDate và AccountStatus: Member không được auto renew, không có email renew, renewal chạy trước khi downgrade được áp dụng.
- `K-renewal-005` ProcessChargeAsync bỏ qua charge mà không email, không log lý do: Auto renew không thu tiền, không có email renew hay email thất bại, sau downgrade hoặc với customer không có payment method mặc định.
- `K-renewal-006` Renew thành công vẫn cập nhật joint member đã bị loại: Sửa luồng renew joint membership, member đã bị loại khi downgrade vẫn có `ExpiryDate` mới.
- `K-renewal-007` Member hủy auto renew bị MembershipJob cho hết hạn, StripeJob bỏ qua: Không có email renew sau downgrade, chuẩn bị dữ liệu test renewal (cần `AutoRenewal = true`, payment method mặc định, `ExpiryDate` đã qua).
- `K-renewal-008` CancelSubscription là luồng tắt AutoRenewal khi hủy: Member bị `AutoRenewal = false` kèm `CancellationDate`, điều tra ai hoặc luồng nào hủy auto renew.
- `K-renewal-009` Ngày thu Direct Debit tiếp theo khác RenewalDate: QA hỏi vì sao next payment date khác renewal date, hoặc ngày thu rơi sang tháng sau.

## [stripe-webhook](stripe-webhook.md)

- `K-stripe-webhook-001` Xử lý payment_failed và checkout.session.expired: Sửa xử lý thanh toán thất bại hoặc bỏ dở, repay. _(suy luận)_
- `K-stripe-webhook-002` Upgrade thất bại có thể để member kẹt OnHold: Member còn hạn bị OnHold sau upgrade thất bại.

## [testing](testing.md)

- `K-testing-001` Có project test BoApi.Tests nhưng CI không chạy test: Viết hoặc tổ chức unit test cho Membership, đánh giá mức kiểm chứng của một thay đổi, cấu hình CI chạy test.
- `K-testing-002` CustomerDbContext.SaveChanges() ghi đè CreatedDate: Test cần lùi ngày tạo.
- `K-testing-003` Service phụ thuộc CustomerDbContext cụ thể và DateTime trực tiếp: Chọn chỗ bắt đầu viết test cho Membership, cần giả lập thời gian hay DB.
