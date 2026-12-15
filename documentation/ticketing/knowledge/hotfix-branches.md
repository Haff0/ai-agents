# Hotfix branches

## K-hotfix-branches-001 · Nhánh hotfix khách hàng còn netcoreapp3.1, chưa có Redis
- Điều cần biết: Nhánh hotfix/<client>/* còn netcoreapp3.1, EF Core 5, chưa có Redis; không build bằng local/fast-build, cherry-pick commit dùng Redis sẽ lỗi biên dịch.
- Khi nào dùng: Backport hoặc cherry-pick vào nhánh hotfix khách hàng.
- Bằng chứng: unverified: log dep-348; nguồn jira dep-348
- Độ tin cậy: suy luận
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15
