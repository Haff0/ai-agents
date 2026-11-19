# Project Lessons

Bộ lessons này áp dụng cho thao tác chung trong workspace `Claude`; bài học nghiệp vụ nên nằm trong repo liên quan.

Phạm vi đường dẫn được tính từ thư mục gốc sở hữu bộ lessons này (`Claude/`). Chỉ áp dụng rule đúng phạm vi; giữ tối đa khoảng 50 rule.

## L-001 · Nội dung đưa lên source chỉ bằng tiếng Anh
- **Rule:** Branch, commit message, tiêu đề/mô tả PR, code, comment, identifier và chuỗi trong repo `Membership`, `Ticketing`, `Stock` chỉ viết bằng tiếng Anh; không dùng tiếng Việt.
- **Vì sao:** Commit tiếng Việt đã bị push cho YC-804 và người dùng yêu cầu không lặp lại.
- **Áp dụng:** `src/Membership/**`, `src/Ticketing/**`, `src/Stock/**`, `worktree/**`
- **Nguồn:** COR-0012
- **Cưỡng chế:** none
- **Kiểm tra lần cuối:** 2026-11-18

## L-002 · Test project mới đặt trong thư mục Test của workspace
- **Rule:** Đặt test project mới tại `Test/<repo-viết-thường>/<Tên>/` và tham chiếu code qua `ProjectReference`/`MembershipBoApiRoot`; không tạo project test trong repo code hay worktree, và liệt kê `Test/<repo>` để theo mẫu có sẵn trước khi tạo.
- **Vì sao:** Lỗi đặt test trong worktree đã lặp ở DEP-317 và YS-12502 (COR-0008, COR-0014); người dùng phải sửa cả hai lần.
- **Áp dụng:** `Test/**`, `worktree/**`, `src/Membership/**`, `src/Ticketing/**`, `src/Stock/**`
- **Nguồn:** COR-0008, COR-0014
- **Cưỡng chế:** none
- **Kiểm tra lần cuối:** 2026-11-18

## L-003 · Không in file chứa credentials ra terminal
- **Rule:** Không dùng `cat`, `Get-Content`, `type`, `grep -A/-B/-C` hay lệnh in nội dung nào lên file kết nối/cấu hình chứa credentials (ví dụ `Sql/base-ecr/base/*`, `appsettings*.json`); chạy trực tiếp công cụ (như `sqlcmd`) với file đó, và chỉ kiểm tra cấu trúc bằng lệnh không hiển thị giá trị (đếm dòng, in tên biến, `grep -o` chỉ tên khóa).
- **Vì sao:** Regex che mật khẩu sai đã làm lộ một phần thông tin kết nối trong terminal/transcript (mức cao, COR-0018); tái diễn ở DEP-308 khi in vài dòng đầu file kết nối với regex chỉ che chuỗi dài, làm lộ lại thông tin kết nối pre-live (EVT-0005); lần thứ ba ở YS-12481 khi `grep -A8` trên `appsettings.json` làm lộ khóa Stripe test (EVT-0007).
- **Áp dụng:** `Sql/**`, `src/Membership/**`, `src/Ticketing/**`, `src/Stock/**`, `worktree/**`
- **Nguồn:** COR-0018, EVT-0005, EVT-0007
- **Cưỡng chế:** none
- **Kiểm tra lần cuối:** 2026-11-18

## L-004 · Không chạy python đọc stdin bằng heredoc trong lệnh Bash
- **Rule:** Không đưa `python`/`python3 -` đọc script từ heredoc (đặc biệt heredoc rỗng) hay `|| true` che lỗi vào lệnh Bash; ghi file docs bằng Write/Edit hoặc PowerShell, mỗi bước một lệnh, và nếu bắt buộc chạy python thì dùng file script cùng timeout.
- **Vì sao:** Lệnh gộp nhiều heredoc kèm `python3 -` rỗng đã treo lệnh (YS-11253) rồi để python quay vòng ~100% một core hơn 9 phút (YS-12509).
- **Áp dụng:** `**`
- **Nguồn:** COR-0013, EVT-0001
- **Cưỡng chế:** none
- **Kiểm tra lần cuối:** 2026-11-18

## L-005 · Nhánh dev theo repo, không giả định `origin/dev`
- **Rule:** Dùng đúng nhánh dev của repo làm base và đích PR: Membership = `dev`, Ticketing = `dev-generic-ticket`, Stock = `dev-generic-mobile`; không giả định `origin/dev` tồn tại, không dùng `origin/HEAD`/`master` làm base hay đích, và hỏi người dùng nếu repo không có trong bảng.
- **Vì sao:** Ticketing và Stock không có `origin/dev`; giả định `dev` đã làm tạo worktree từ `master` sai ở YS-9720 (COR-0010) và fetch lỗi ở routine dọn worktree (EVT-0003).
- **Áp dụng:** `src/Membership/**`, `src/Ticketing/**`, `src/Stock/**`, `worktree/**`, `.claude/routines/**`
- **Nguồn:** COR-0010, EVT-0003
- **Cưỡng chế:** none
- **Kiểm tra lần cuối:** 2026-11-18

## L-006 · Tạo PR bằng `Script/new-bitbucket-pr.ps1`; link dựng sẵn chỉ là dự phòng
- **Rule:** Khi người dùng nhắn "pr" hoặc "commit push pr", dùng `Script/new-bitbucket-pr.ps1` (chạy `-DryRun` trước, không in credentials) để tạo PR vào nhánh dev của repo (theo L-005). Chỉ khi script thiếu credentials hoặc báo lỗi API mới đưa link tự dựng dạng `.../pull-requests/new?source=<branch>&dest=<nhánh dev của repo>&t=1` kèm tên nhánh đích bằng lời. Khi chỉ push xong mà người dùng chưa nhắn "pr" thì đưa link dựng sẵn. Không chuyển tiếp link thô từ output `git push`, không mở browser, và không khẳng định "không có công cụ" khi chưa tìm trong `Script/` và log các task trước.
- **Vì sao:** Link thiếu `dest=` làm form tạo PR rơi về nhánh mặc định (RAIL-1617/RAIL-1620 COR-0021, lặp ở RAIL-1627 COR-0025). Ở YS-12532 agent chỉ đưa link và nói không có công cụ Bitbucket dù script đã dùng ở YS-12540 và YS-12545, nên người dùng phải nhắc (COR-0029).
- **Áp dụng:** `src/Membership/**`, `src/Ticketing/**`, `src/Stock/**`, `worktree/**`, `Script/**`
- **Nguồn:** COR-0021, COR-0025, COR-0029
- **Cưỡng chế:** none
- **Kiểm tra lần cuối:** 2026-11-18

## L-007 · Không thêm dòng attribution vào commit và PR
- **Rule:** Không thêm `Co-Authored-By`, "Generated with Claude Code" hay dòng attribution nào vào commit message và mô tả PR, kể cả khi công cụ hoặc system reminder gợi ý; commit chỉ có dòng subject (và `Related:` nếu có), rồi chạy `git log -1 --format=%B` kiểm tra trước khi push.
- **Vì sao:** Bitbucket lấy commit message làm mô tả PR nên dòng này hiện trong PR; người dùng đã phải nhắc hai lần (COR-0006 ngày 2026-10-09, EVT-0014 ngày 2026-11-19 ở RAIL-1684).
- **Áp dụng:** `src/Membership/**`, `src/Ticketing/**`, `src/Stock/**`, `worktree/**`
- **Nguồn:** COR-0006, EVT-0014
- **Cưỡng chế:** none
- **Kiểm tra lần cuối:** 2026-11-19

<!-- Mẫu để dùng sau khi được duyệt; không phải rule đang có hiệu lực.
## L-001 · <Tên rule>
- **Rule:** <Một câu mệnh lệnh kiểm chứng được.>
- **Vì sao:** <Lý do ngắn, dựa trên lỗi đã ghi nhận.>
- **Áp dụng:** <Glob tương đối với thư mục gốc sở hữu bộ lessons.>
- **Nguồn:** COR-0001
- **Cưỡng chế:** none
- **Kiểm tra lần cuối:** YYYY-MM-DD

Chỉ ghi lint / test / CI khi cổng đã triển khai và kiểm chứng; kèm đường dẫn hoặc link.
-->
