# Quy tắc: kiểm chứng build/test qua fast-build và giới hạn an toàn

## Phạm vi và nguồn thẩm quyền duy nhất

- Áp dụng cho mọi task và mọi AI làm việc trong workspace (sửa code, sửa lỗi, refactor, review, tài liệu, tích hợp và triển khai).
- Đây là **nơi duy nhất nêu khi nào được build/test và giới hạn của nó**. Các file khác (`README`, `workspace-conventions.md`, `worktree.md`, `task-workflow`, các skill khác) chỉ trỏ tới đây, không nhắc lại điều kiện riêng; nếu thấy chỗ nào còn ghi khác đi thì quy tắc tại file này thắng.
- Các giá trị `<repos-dir>`, `<worktrees-dir>`, `<docs-dir>`, `<projectSkillsDir>`, `reposFile` lấy từ `ai/project.json`.

## Được phép tự động chạy (không cần hỏi lại người dùng)

Sau khi sửa code (bước Verification), AI tự động chạy build và unit test liên quan theo đúng đường chuẩn thay vì bỏ qua chỉ kiểm bằng đọc code (gom chạy một lần sau khi hoàn tất cụm chỉnh sửa của task, tránh build lặp lại sau từng dòng sửa nhỏ):

1. **Repo dự án trong `<repos-dir>/` khi dự án có skill `fast-build` (`<projectSkillsDir>/fast-build/SKILL.md`):** chạy qua script/skill `fast-build` (trong worktree `fast-build-<task>` hoặc wrapper chuẩn của dự án như `Start-FastBuild.ps1` / `Deliver-JiraTask.ps1 -NoPush`). **Tuyệt đối không** chạy `dotnet build`/`dotnet test`/`msbuild` trực tiếp trong `<repos-dir>/<Repo>` hay trong task worktree thường (hook `ai/hooks/build-guard-hook.ps1` chặn; bị chặn thì dừng và đi đúng đường `fast-build`, không lách).
2. **Repo dự án cấu hình không dùng `fast-build` (`fastBuild: false` trong file `reposFile`) hoặc dự án chưa có skill `fast-build`:** chạy build và unit test cục bộ trong worktree của task (qua wrapper chuẩn của dự án nếu có; không chạy ở checkout chính `<repos-dir>/<Repo>`).
3. **Tạo EF migration mới:** chạy theo skill `add-migration` (`<projectSkillsDir>/add-migration/SKILL.md`, trong worktree `migration-<task>`) khi dự án có skill đó.
4. **Bộ công cụ nội bộ của workspace (`ai/`, `<projectSkillsDir>/..`, các project/script ngoài `<repos-dir>/`):** được tự chạy lệnh build, typecheck và bộ test tự động cục bộ của công cụ bị ảnh hưởng (`dotnet build`, `npm run build`/`typecheck`, `vitest`, `ai/tools/tests/Test-*.ps1`...) trước khi hoàn tất hoặc publish.

- Với task chỉ đọc (phân tích, review, trả lời câu hỏi, sửa tài liệu) không thay đổi mã nguồn thực thi: không cần tự chạy build/test trừ khi người dùng yêu cầu kiểm chứng thực thi.

## Bắt buộc hỏi và được người dùng đồng ý trước khi chạy

Trước khi gọi script, test project hoặc công cụ chưa rõ hành vi, đọc cấu hình/lệnh liên quan để xác định có chạm các giới hạn dưới đây hay không. Nếu thuộc một trong các mục sau (hoặc chưa xác định được), **bắt buộc hỏi và chờ người dùng đồng ý**:

1. **Nhánh `hotfix/`, `prelive/`, `release/` lệch base hoặc khác `TargetFramework` so với `local/fast-build`:** phải kiểm tra thực tế `TargetFramework` và độ lệch commit trước, báo người dùng và chỉ chạy wrapper hotfix khi được đồng ý.
2. **Mọi lệnh hoặc test có kết nối Database thật, server thật hoặc dịch vụ ngoài** (đọc cấu hình test trước; test tích hợp/manual cần DB hoặc server thật thì không tự chạy và ghi rõ là chưa xác minh).
3. **Chạy ứng dụng (`dotnet run`, mở server ứng dụng dự án, hoặc chạy app nối UAT — giữ nguyên đầy đủ 6 bước của mục "Chạy app nối UAT" bên dưới).**
4. **Kích hoạt CI/CD từ xa** (đẩy nhánh/tag, deploy).

## Chạy app nối UAT

Áp dụng khi người dùng yêu cầu chạy app để test với UAT (app chạy trên máy này, nối database hoặc dịch vụ UAT).

1. Trước khi chạy, đọc code của đúng tính năng sắp test và phần khởi động app, rồi nêu ngắn từng rủi ro kèm cách giảm: ghi dữ liệu, job nền, queue, email, thanh toán, dịch vụ ngoài, token đăng nhập.
2. Hỏi người dùng có muốn chạy không. Chưa được đồng ý thì không chạy.
3. Được đồng ý thì AI được build trong worktree của task, chạy app và tự gọi request để test (ví dụ bằng `curl`). Cách test khác cũng được khi đã nằm trong phần nêu rủi ro và được đồng ý.
4. Đồng ý chỉ áp dụng cho lần chạy, tính năng và rủi ro đã nêu. Đổi tính năng hoặc có rủi ro mới (ví dụ sau khi sửa code thì request bắt đầu ghi dữ liệu) thì nêu và hỏi lại.
5. Dữ liệu do app ghi khi xử lý request đã được đồng ý nằm trong phạm vi cho phép. Truy vấn database trực tiếp vẫn chỉ SELECT (`ai/rules/database-access.md`). Không gọi request xóa dữ liệu khi người dùng chưa yêu cầu rõ.
6. Hook hoặc bộ phân loại quyền chặn thì dừng và báo người dùng, không lách.

## Đọc soát mã nguồn và báo cáo trung thực

- Build/test xanh không thay thế việc tự đọc soát mã nguồn: luôn đọc toàn bộ diff thuộc task, đối chiếu yêu cầu và lần theo các nơi gọi, phụ thuộc, cấu hình, kiểu dữ liệu, các nhánh hành vi, trường hợp biên và luồng xử lý liên quan. Với mỗi kết luận quan trọng, nêu căn cứ bằng `file:dòng` khi có thể.
- Báo cáo rõ ràng, tách bạch phần **đã chạy thật** (lệnh/wrapper, phạm vi project/test, kết quả thật) với phần **chưa xác minh thực thi** (test chạm DB/server thật, luồng UAT, manual check, nhánh hotfix chưa được duyệt chạy).
- Không bao giờ khẳng định kiểm tra DB, UAT hay manual chưa chạy là đã pass; kết quả chạy có sẵn từ trước phải ghi rõ nguồn/phạm vi, không trình bày như đã chạy lại cho thay đổi hiện tại.
- Khi không có phép chạy nào áp dụng được (ví dụ task chỉ đọc hoặc toàn bộ test liên quan đều cần DB/dịch vụ thật chưa được duyệt), ghi rõ: **"Đã kiểm tra bằng đọc mã nguồn; chưa chạy build/test cho phần <phạm vi/lý do>."**

## Quan hệ với task-workflow và worktree

- Bước 5 (Verification) của skill `task-workflow` dùng đúng quy tắc này: tự động chạy phần build/test được phép sẵn ở trên kèm tự đọc soát diff, còn các mục cần xin phép chỉ chạy khi người dùng đã đồng ý.
- Mọi thao tác build/test của repo dự án thực hiện trong worktree theo `ai/rules/worktree.md`, không chạy ở checkout chính `<repos-dir>/<Repo>`, và ghi lệnh cùng kết quả thật vào log task. Nếu dự án có skill `fast-build` (`<projectSkillsDir>/fast-build/SKILL.md`) thì build/test của các repo dùng `fast-build` chạy trong worktree `fast-build-<task>` (hoặc qua wrapper chuẩn của dự án), không chạy trực tiếp trong worktree của task. Nếu task cần EF migration và dự án có skill `add-migration` (`<projectSkillsDir>/add-migration/SKILL.md`) thì tạo migration theo skill đó rồi cherry-pick về worktree của task. Nếu mới tạo test project thì đặt theo vị trí test mà tài liệu workspace của dự án hoặc `LESSONS.md` quy định cho repo đó.

## Output gọn: không đưa log vào ngữ cảnh

- Không đưa log build/test đầy đủ, diff đầy đủ hay ảnh chụp màn hình vào ngữ cảnh; mỗi thứ nằm lại ngữ cảnh sẽ được tính lại ở mọi lượt sau.
- Khi được phép chạy lệnh dài (build, test, script nhiều output), chạy qua `pwsh -NoProfile -File ai/tools/Invoke-Quiet.ps1 -Command "<lệnh>" [-WorkDir <thư mục>] [-Tail 20]`. Script ghi toàn bộ log ra file, in một dòng JSON gồm `exitCode`, `log` (đường dẫn), `summary` (dòng lỗi, test lỗi kèm thông báo, dòng tổng kết) và `tail`; exit code của lệnh được giữ nguyên. Nó chỉ đổi cách in kết quả, không thay quy tắc ở trên, skill `fast-build` hay hook build-guard.
- Chỉ đọc `summary`. Cần xem một dòng cụ thể thì mở file `log` bằng `Grep` hoặc `Read` có `offset`/`limit`, không đọc cả file.
- Diff: dùng `diff --stat` hoặc diff giới hạn theo file/hunk, không in toàn bộ diff.
- Ảnh chụp màn hình: khi chỉ cần chữ trên trang, dùng `get_page_text` hoặc `read_page` thay cho ảnh.

Căn cứ và giới hạn của quy tắc này: [../notes/build-test-rationale.md](../notes/build-test-rationale.md) (tài liệu tham khảo, không bắt buộc đọc).
