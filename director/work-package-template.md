---
id: PKG-001            # <plan-id>-<seq>, duy nhất
plan: 001              # plan nguồn trong documentation/plans/
title: Ngắn gọn, động từ đầu câu
role: implementer      # xem roles.md
tier: T2               # kết quả routing; ghi kèm routing_source
routing_source: triage # rule | triage | fallback | manual
cli: claude            # claude | codex | gemini
depends_on: []         # danh sách id package phải Accepted trước
files_scope:           # glob; implementer chỉ được ghi trong đây
  - src/Hrm.Domain/**
read_scope:            # được đọc thêm (không ghi)
  - src/Hrm.Application/Abstractions/**
branch: ai/001/PKG-001
timeout_minutes: 15
repo_alias: main       # optional; host binds explicit multi-repo packages to one target
candidates: 1          # 1..3; >1 cần Candidates:Enabled và baseline build/test xanh
---

# Mục tiêu
Một đoạn: kết quả cuối cùng cần có.

# Bối cảnh
Trích đúng phần plan liên quan + quyết định thiết kế đã chốt. Không bắt AI tự đọc cả repo.

# Việc phải làm
1. ...
2. ...

# Ràng buộc
- Phong cách code theo file lân cận; không thêm dependency mới nếu không ghi ở đây.
- Không sửa file ngoài `files_scope`.
- Khai báo scope chính xác; scope rỗng là read-only. CI/Docker/manifest/scripts/hook vẫn cần duyệt dù nằm trong scope. Không yêu cầu agent tự commit: host kiểm guardrail/secret trước commit. Dispatch bị Blocked nếu cần duyệt; sửa package sau khi operator xem xét, không dùng scope rộng để bỏ qua policy.

# Kiểm chứng bắt buộc
```
dotnet build AI-Tool-Management.sln
dotnet test  AI-Tool-Management.sln --filter "<filter nếu có>"
```
# Đầu ra
Phải tuân thủ [`director/output-contract.md`](output-contract.md): `result.json` + patch + `report.md`.
