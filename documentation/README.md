# Docs Index

Workspace: `C:\Users\user\source\repos\Claude`

Start with the README for the relevant project. Read focused rule documents before larger flow documents, then verify against live code before making behavior claims or proposing fixes.

## Cấu trúc thư mục hiện tại

Đối chiếu ngày 2026-10-09. `Claude/` là workspace chứa nhiều repository, không phải một Git repository chung. Tên thư mục trên đĩa là `Membership`, `Ticketing`, `Stock` và `Test`; các tên `Codex-Membership`, `Codex-Ticketing`, `Codex-Test` trong tài liệu cũ không còn là đường dẫn tương đối hiện tại.

```text
Claude/
├── src/
│   ├── Membership/             # Git repository; solution BoApi/BoApi.sln
│   ├── Ticketing/              # Git repository; solution BoApi/BoApi.sln
│   └── Stock/                  # Git repository; solution BoApi/BoApi.sln
├── Test/
│   ├── PostmanTest/
│   │   ├── PostmanPlaywrightRunner/  # Git repository riêng
│   │   └── postman/                  # Bộ dữ liệu Postman
│   └── ticketing/
│       └── GiftAidRegression/        # Bộ kiểm tra Gift Aid
├── Script/                     # PowerShell hỗ trợ Jira và Postman
├── documentation/                   # Tài liệu dùng chung và theo nghiệp vụ
│   ├── membership/
│   ├── ticketing/
│   ├── engineering-director/
│   └── lessons/
├── .agents/
│   ├── skills/
│   └── workflows/
├── .vscode/                    # Cấu hình editor
├── worktree/                   # Các checkout phục vụ tác vụ
├── node_modules/               # Dependencies được cài bằng npm
├── AGENTS.md                   # Quy tắc thao tác trong workspace
├── Directory.Build.props       # Cấu hình MSBuild dùng chung
├── Directory.Build.targets     # Quy tắc include migration/snapshot
├── dotnet-tools.json           # Khai báo công cụ csharpier
├── package.json                # Dependencies opencode-ai và Biome
├── package-lock.json           # Khóa phiên bản dependencies npm
└── ticketing-membership.code-workspace
```

### Định nghĩa và ranh giới

| Đường dẫn | Vai trò / cách sử dụng |
| --- | --- |
| `src/Membership/` | Source Membership; code nằm trong `BoApi/`, có thêm `docs/` và `Scripts/`. |
| `src/Ticketing/` | Source Ticketing; code nằm trong `BoApi/`, có thêm `Scripts/`. |
| `src/Stock/` | Source Stock; code nằm trong `BoApi/`. |
| `Test/` | Thư mục chứa tài nguyên kiểm thử; không phải Git root chung. Git root runner là `Test/PostmanTest/PostmanPlaywrightRunner/`. |
| `Script/` | Script workspace, khác với `Scripts/` bên trong từng repo. |
| `documentation/` | `membership/` và `ticketing/` là tài liệu, khác với các thư mục source viết hoa ở root. |
| `worktree/` | Chia theo repo với tiền tố `wt-`: `worktree/wt-Membership/`, `worktree/wt-Ticketing/`, `worktree/wt-Stock/`; mỗi checkout nằm trong thư mục con của repo tương ứng, tên checkout giữ nguyên. Hiện có `wt-Membership/{YS-12474-membership,dep-308-membership}` và `wt-Ticketing/{dep-308-ticketing,RAIL-1099,YT-2558-merge-dev-generic-ticket}`; `wt-Stock/` đang trống. `YS-12474-membership` được repo `Claude/Membership` quản lý; `dep-308-membership`, `dep-308-ticketing`, `RAIL-1099`, `YT-2558-merge-dev-generic-ticket` có `.git` trỏ tới metadata ở workspace `Codex`. Cần kiểm tra Git root và remote trước khi sử dụng. |
| `Directory.Build.props` / `Directory.Build.targets` | Tắt implicit Git SourceLink; với project `Entities`, loại các migration khỏi compile mặc định rồi include lại `*ModelSnapshot.cs`. Các project con có thể có cấu hình riêng. |

Ba solution `src/Membership/BoApi/BoApi.sln`, `src/Ticketing/BoApi/BoApi.sln`, `src/Stock/BoApi/BoApi.sln` đều tồn tại. Các nhóm project/thư mục trực tiếp gồm `BoApi`, `Common`, `DTOs`, `Entities`, `Infrastructure`, `Repositories`, `Services`. Phần này định nghĩa cấu trúc thư mục; chưa xác nhận toàn bộ hành vi nghiệp vụ hoặc trạng thái chạy của từng hệ thống.

Khi thao tác Git, dùng repo cụ thể, ví dụ `git -C Membership status --short`. Không chạy Git ở root `Claude/`. `wt/` và `.worktrees/` không có ở root trong lần kiểm tra này.

## Project Documentation

| Project | Documentation | Scope |
| --- | --- | --- |
| Membership | [Membership README](membership/README.md) | Membership payments, renewal, Stripe webhooks, Direct Debit and Membership-side Gift Aid allocation API |
| Ticketing | [Ticketing README](ticketing/README.md) | Deposit payment links, timeout jobs and Ticketing-side Gift Aid synchronization |

Gift Aid documentation lives with the project that owns the API or caller. Each project README links to the related documentation in the other project.

## Shared Documentation

- [Current architecture](current-architecture.md): workspace architecture snapshot; verify current behavior against code.
- [Skills index](skills-index.md): local agent skill inventory.
- [Lessons](lessons/README.md): workspace lessons and correction workflow.
- [Jira task logs](jira-tasks/README.md): nhật ký theo từng Jira task (research, sửa code, kiểm chứng); quy trình ở skill `.claude/skills/jira-task/SKILL.md`.
- [Document template](_template.md): format for new feature and flow documents.

Place new project documents in `membership/` or `ticketing/` and add them to that project's README. Keep shared workspace documents in this folder.

