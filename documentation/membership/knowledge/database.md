# Database (membership)

## K-database-001 · Mã membership MEMxxxxx nằm ở cột Members.Code
- Điều cần biết: Mã hiển thị dạng `MEM00019713` là `Members.Code` (email renew dùng nó làm MemberNumber), không phải `AccountNumber`; lọc theo `AccountNumber` không ra dòng nào.
- Khi nào dùng: Tra member theo mã MEM trong DB, viết query điều tra membership.
- Bằng chứng: query SELECT trên UAT CADW trong session 4807374b
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-16
