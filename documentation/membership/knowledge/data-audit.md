# Data audit

## K-data-audit-001 · Đọc cột audit để biết nguồn tạo member và charge
- Điều cần biết: CreatedBy của member migrate bắt đầu bằng Spindog Data Migration, nhiều member migrate không có MemberCharges; CreatedBy NULL là tạo qua BoApi; charge do job tạo có CreatedBy rỗng; UpdatedBy của AMM thường không cập nhật.
- Khi nào dùng: Điều tra nguồn dữ liệu member hoặc charge.
- Bằng chứng: unverified: kết quả SELECT trong log YS-12543; nguồn jira YS-12543
- Độ tin cậy: suy luận
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15
