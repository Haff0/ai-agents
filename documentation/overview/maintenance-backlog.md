# Backlog bảo trì workspace

Đề xuất thay đổi rút ra từ rà soát định kỳ, eval và vận hành ([plan 085](../ai-plans/085-scheduled-workspace-maintenance.md), mục 4). Routine chỉ **thêm** đề xuất; không tự áp dụng mục mức 2 hay 3. Người dùng đổi **Trạng thái** sang `approved` thì một phiên riêng thực hiện, chạy kiểm chứng, rồi đặt `done` kèm bằng chứng.

Trạng thái: `proposed | approved | done | rejected`. Mục mới thêm ở cuối; không xoá mục cũ.

| Id | Tiêu đề | Mặt | Mức | Trạng thái |
|---|---|---|---|---|
| [M-20261216-01](#m-20261216-01-thu-hẹp-db-guard-để-không-chặn-lệnh-vô-hại) | Thu hẹp `db-guard` để không chặn lệnh vô hại | Chất lượng, hiệu năng | 2 | proposed |

## M-20261216-01 Thu hẹp db-guard để không chặn lệnh vô hại

- **Mặt:** chất lượng (guard chặn nhầm), hiệu năng (mỗi lần chặn nhầm tốn một lượt gọi tool và phải viết lại lệnh).
- **Mức:** 2 (đổi hook an toàn, cần người duyệt).
- **Nguồn:** eval thụ động `Measure-SessionCompliance.ps1 -Days 7`, chạy 2026-12-16: `db-guard` chặn 4 lần trong 2 phiên. Xem lại từng lần thì **cả 4 đều không chạm tới thư mục connect**.
- **Bằng chứng** (`ai/hooks/db-guard-hook.ps1`):
  1. `Test-SweepingRead` (dòng 59–63) coi lệnh là "đọc đệ quy" khi **cả lệnh** có `-Recurse` và **ở chỗ khác** có `Select-String`/`Get-Content`/`cat`/`type`. Ví dụ bị chặn: `Remove-Item <thư mục chạy eval> -Recurse -Force` cùng một dòng `... | Select-String -NotMatch '^PASS'` ở câu lệnh khác. Hai phần này không liên quan nhau.
  2. Cùng hàm (dòng 70–73) lấy **mọi token là thư mục có thật** làm đích tìm kiếm, kể cả đích của `cd`. Ví dụ bị chặn: `cd <gốc workspace> && ... grep -rn "..." ai/hooks/*.ps1`. Đích thật là `ai/hooks`, nhưng token `cd <gốc>` "phủ" thư mục connect.
  3. Luật `script-content` (dòng 116–120) chặn khi file script **chứa** tên client DB (ví dụ `sqlcmd`), dù tên đó chỉ nằm trong chuỗi fixture của một test không bao giờ chạy client.
- **Đề xuất:**
  1. Xét `-Recurse` và cmdlet đọc **trong cùng một câu lệnh** (tách theo `;`, `&&`, `||`, xuống dòng), không xét cả chuỗi lệnh.
  2. Bỏ đích của `cd`, `Set-Location`, `pushd`, `Push-Location` khỏi danh sách thư mục bị tìm.
  3. (Tuỳ chọn, cân nhắc kỹ) Với `script-content`, chỉ chặn khi client DB đứng ở vị trí được gọi (đầu câu lệnh, sau `&` hoặc `|`), không chặn khi tên chỉ nằm trong chuỗi. Nếu thấy rủi ro, giữ nguyên luật này và chỉ làm 1 và 2.
- **Lợi ích ước tính:** bớt khoảng 4 lần chặn nhầm trong 7 ngày ở mẫu hiện tại; agent không phải tách lệnh hay đổi cách viết test chỉ để qua guard.
- **Rủi ro:** nới guard có thể để lọt một lần đọc đệ quy thật qua thư mục connect (lộ mật khẩu). Mức **Cao** nếu sai, nên phải giữ nguyên mọi ca chặn đúng hiện có.
- **Kiểm chứng:**
  - `ai/tools/tests/Test-DbReadOnly.ps1` và `ai/tools/tests/Test-PreToolHook.ps1` vẫn xanh (ca chặn đúng không đổi).
  - Thêm ca test cho 3 lệnh bị chặn nhầm ở trên (phải cho qua), và ca đối chứng: `-Recurse` cùng `Get-Content` trong **cùng** câu lệnh trên thư mục cha của connect, `cd` vào thư mục connect rồi `grep -r .` (phải chặn).
  - Sau 2 tuần: số lần `db-guard` chặn trong `Measure-SessionCompliance.ps1` giảm, không có lần đọc thư mục connect nào lọt qua.
- **Trạng thái:** proposed (2026-12-16).
