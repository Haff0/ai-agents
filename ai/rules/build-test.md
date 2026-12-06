# Quy tắc: chỉ build/test khi người dùng yêu cầu rõ ràng

## Phạm vi

- Áp dụng cho mọi task và mọi AI làm việc trong repo, bao gồm sửa code, sửa lỗi, refactor, review, tài liệu, tích hợp và triển khai.
- Mặc định kiểm tra bằng cách đọc mã nguồn và suy luận có căn cứ. Không tự chạy build hoặc test để hoàn tất task (trừ ngoại lệ đã được cho phép sẵn ở mục "Ngoại lệ" bên dưới).
- Yêu cầu chung như "sửa lỗi", "hoàn thành task", "kiểm tra lại" hoặc "làm theo plan" không phải là cho phép chạy build/test.
- Khi plan, skill, checklist hoặc workflow yêu cầu build/test, vẫn phải tuân theo giới hạn này, trừ khi người dùng đã yêu cầu rõ việc chạy đó.

## Điều kiện được chạy

- Chỉ chạy build/test khi người dùng yêu cầu rõ ràng; chỉ chạy đúng loại, mục tiêu và phạm vi được yêu cầu. Cho phép build không đồng nghĩa với cho phép test và ngược lại.
- Áp dụng với mọi công cụ và cách gọi: CLI, IDE, script, task runner, container, CI hoặc dịch vụ từ xa. Không kích hoạt chúng để thực hiện build/test thay cho lệnh trực tiếp.
- Trước khi gọi script hoặc công cụ, đọc cấu hình/lệnh liên quan để xác định có build/test ngầm hay không. Không tự chạy nếu có, hoặc chưa xác định được.
- Test với tùy chọn bỏ qua build vẫn là chạy test; không được tự chạy.
- Khi chưa được yêu cầu chạy, hoàn tất phần công việc có thể kiểm tra bằng đọc mã nguồn và ghi rõ giới hạn. Không tự xin chạy build/test chỉ để đáp ứng checklist mặc định.

## Ngoại lệ: đã được người dùng cho phép sẵn

- Đây là nơi duy nhất nêu khi nào được build/test và giới hạn của nó. Các file khác (`README`, `worktree.md`, `task-workflow`, skill khác) chỉ trỏ tới đây, không nhắc lại điều kiện; nếu thấy chỗ nào còn nhắc khác đi thì mục này thắng.
- Được cho phép sẵn (từ 2026-11-26): build và test chạy trong worktree `fast-build-<task>` của skill `fast-build` (`ai-project/skills/fast-build/SKILL.md`). Không cần hỏi lại và không cần yêu cầu riêng cho từng lần; chạy sau khi sửa code như bước kiểm chứng của task. Skill đó chỉ nói chạy ở đâu và chạy thế nào (chạy nền).
- Phạm vi được phép: `dotnet build` của `BoApi/BoApi/BoApi.csproj` (hoặc solution) và `dotnet test` của các test project liên quan đến thay đổi, chỉ trong worktree đó.
- Không được phép sẵn, vẫn cần yêu cầu rõ như các mục trên: build/test ngoài worktree đó (worktree của task, checkout chính, dự án khác); mọi lệnh có chạm DB (đọc cấu hình test trước; test cần kết nối DB hoặc server thật thì không chạy và ghi là chưa xác minh); chạy ứng dụng (nối UAT thì theo mục "Chạy app nối UAT"); kích hoạt CI (đẩy tag hoặc nhánh).

## Chạy app nối UAT

Áp dụng khi người dùng yêu cầu chạy app để test với UAT (app chạy trên máy này, nối database hoặc dịch vụ UAT).

1. Trước khi chạy, đọc code của đúng tính năng sắp test và phần khởi động app, rồi nêu ngắn từng rủi ro kèm cách giảm: ghi dữ liệu, job nền, queue, email, thanh toán, dịch vụ ngoài, token đăng nhập.
2. Hỏi người dùng có muốn chạy không. Chưa được đồng ý thì không chạy.
3. Được đồng ý thì AI được build trong worktree của task, chạy app và tự gọi request để test (ví dụ bằng `curl`). Cách test khác cũng được khi đã nằm trong phần nêu rủi ro và được đồng ý.
4. Đồng ý chỉ áp dụng cho lần chạy, tính năng và rủi ro đã nêu. Đổi tính năng hoặc có rủi ro mới (ví dụ sau khi sửa code thì request bắt đầu ghi dữ liệu) thì nêu và hỏi lại.
5. Dữ liệu do app ghi khi xử lý request đã được đồng ý nằm trong phạm vi cho phép. Truy vấn database trực tiếp vẫn chỉ SELECT (`ai/rules/database-access.md`). Không gọi request xóa dữ liệu khi người dùng chưa yêu cầu rõ.
6. Hook hoặc bộ phân loại quyền chặn thì dừng và báo người dùng, không lách.

## Kiểm tra mặc định sau khi làm việc

- Đọc toàn bộ diff thuộc task, đối chiếu yêu cầu và lần theo các nơi gọi, phụ thuộc, cấu hình, kiểu dữ liệu và luồng xử lý liên quan.
- Đọc test hiện có hoặc test được sửa để đánh giá các nhánh hành vi, trường hợp biên và khoảng trống kiểm chứng; không chạy test.
- Với mỗi kết luận quan trọng, nêu căn cứ từ mã nguồn bằng `file:dòng` khi có thể; phân biệt điều quan sát được với kết quả dự kiến do suy luận.
- Không coi việc chưa chạy build/test là lỗi hay tự động là blocker của phần sửa code. Các điều kiện nghiệm thu cần thực thi vẫn phải được ghi là chưa xác minh.
- Quy tắc này không thay thế các quy định riêng về đọc file, Git, worktree hoặc định dạng mã nguồn. Công cụ định dạng chỉ được chạy nếu không có bước build/test ngầm.

## Quan hệ với task-workflow và worktree

- Bước 5 (Verification) của skill `task-workflow` dùng đúng quy tắc này: mặc định kiểm bằng đọc mã nguồn; được tự chạy build/test trong worktree `fast-build-<task>` theo mục "Ngoại lệ" ở trên, còn các trường hợp khác chỉ chạy khi người dùng đã yêu cầu rõ.
- Khi được phép chạy, thực hiện trong worktree của task (`ai/rules/worktree.md`), không chạy ở checkout chính, và ghi lệnh cùng kết quả thật vào log task. Nếu dự án có skill `fast-build` (`ai-project/skills/fast-build/SKILL.md`) thì build/test chạy trong worktree `fast-build-<task>` mà skill đó mô tả, không chạy trong worktree của task. Nếu task cần EF migration và dự án có skill `add-migration` (`ai-project/skills/add-migration/SKILL.md`) thì tạo migration theo skill đó rồi cherry-pick về worktree của task. Nếu mới tạo test project thì đặt theo vị trí test mà `ai-project/workspace.md` hoặc `LESSONS.md` quy định cho repo đó, nhưng việc tạo không đồng nghĩa với việc được chạy.
- Phần trên đây không đổi nội dung quy tắc; chỉ làm rõ cách ba tài liệu cùng áp dụng.

## Output gọn: không đưa log vào ngữ cảnh

- Không đưa log build/test đầy đủ, diff đầy đủ hay ảnh chụp màn hình vào ngữ cảnh; mỗi thứ nằm lại ngữ cảnh sẽ được tính lại ở mọi lượt sau.
- Khi được phép chạy lệnh dài (build, test, script nhiều output), chạy qua `pwsh -NoProfile -File ai/tools/Invoke-Quiet.ps1 -Command "<lệnh>" [-WorkDir <thư mục>] [-Tail 20]`. Script ghi toàn bộ log ra file, in một dòng JSON gồm `exitCode`, `log` (đường dẫn), `summary` (dòng lỗi, test lỗi kèm thông báo, dòng tổng kết) và `tail`; exit code của lệnh được giữ nguyên. Nó chỉ đổi cách in kết quả, không thay quy tắc ở trên, skill `fast-build` hay hook build-guard.
- Chỉ đọc `summary`. Cần xem một dòng cụ thể thì mở file `log` bằng `Grep` hoặc `Read` có `offset`/`limit`, không đọc cả file.
- Diff: dùng `diff --stat` hoặc diff giới hạn theo file/hunk, không in toàn bộ diff.
- Ảnh chụp màn hình: khi chỉ cần chữ trên trang, dùng `get_page_text` hoặc `read_page` thay cho ảnh.

## Báo cáo kết quả

- Khi không chạy build/test, ghi: **"Đã kiểm tra bằng đọc mã nguồn; chưa chạy build/test."**
- Nêu kết quả dự kiến, căn cứ và các rủi ro còn lại. Không khẳng định build thành công, test pass hoặc runtime hoạt động chỉ từ việc đọc code.
- Kết quả thực thi có sẵn từ trước phải ghi rõ nguồn/phạm vi; không trình bày như đã chạy lại cho thay đổi hiện tại.


Căn cứ và giới hạn của quy tắc này: [../notes/build-test-rationale.md](../notes/build-test-rationale.md) (tài liệu tham khảo, không bắt buộc đọc).
