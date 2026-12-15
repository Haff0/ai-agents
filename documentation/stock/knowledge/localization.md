# Localization

## K-localization-001 · Localization: DisplayType từ client, Import/Export chỉ xét Active
- Điều cần biết: Localization lưu DisplayType từ body (thiếu thì BO = 0); Export và Import chỉ xét bản ghi Active và so key phân biệt hoa thường, nên import lại có thể tạo key trùng.
- Khi nào dùng: Key sai module, export thiếu key, import tạo key trùng.
- Bằng chứng: `src/Stock/BoApi/Services/Implement/LocalizationService.cs:459`, `:568`; nguồn jira rail-1628
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15
