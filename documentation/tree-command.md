# Lệnh `tree` (Windows)

## Mục đích

`tree` hiển thị cấu trúc thư mục dạng cây của một ổ đĩa hoặc đường dẫn. Trên máy này `tree` là `C:\Windows\system32\tree.com` (kiểm tra bằng `Get-Command tree`), chạy được trong cmd và PowerShell.

## Cú pháp

```
TREE [drive:][path] [/F] [/A]
```

| Tham số | Ý nghĩa |
| --- | --- |
| `[drive:][path]` | Thư mục cần hiển thị. Bỏ trống thì dùng thư mục hiện tại. |
| `/F` | Hiển thị cả tên file trong mỗi thư mục (mặc định chỉ hiển thị thư mục). |
| `/A` | Dùng ký tự ASCII (`+---`, `\---`) thay cho ký tự đồ họa mở rộng. |

`tree` không có tuỳ chọn giới hạn độ sâu hay lọc theo tên. Muốn lọc, xem phần "Mẹo" bên dưới.

## Ví dụ

Chỉ thư mục, từ thư mục hiện tại:

```bash
tree
```

Cả thư mục và file của một đường dẫn:

```bash
tree C:\Users\user\source\repos\Claude\documentation /F
```

Xuất ra file văn bản (dùng `/A` để file không bị lỗi font khi mở bằng editor khác):

```bash
tree documentation /F /A > tree.txt
```

## Mẹo

- Trong PowerShell, nếu muốn gọi chắc chắn bản `tree.com` thì viết `tree.com`, hoặc `cmd /c "tree ..."`.
- Giới hạn độ sâu (ví dụ 2 cấp) bằng PowerShell:

  ```powershell
  Get-ChildItem -Path documentation -Recurse -Depth 1 | Select-Object -ExpandProperty FullName
  ```

- Tránh chạy `tree /F` ở thư mục gốc workspace vì có `worktree`, `bin`, `obj`, `node_modules`; output rất lớn. Chỉ trỏ vào thư mục cần xem.
- Không dùng `tree /F` lên thư mục chứa file credentials rồi dán output ra ngoài nếu tên file nhạy cảm; xem `L-003` trong [LESSONS.md](lessons/LESSONS.md).
- Trong Git Bash, `tree` có thể không có sẵn hoặc là bản khác (cú pháp `-L`, `-I`); dùng `cmd /c "tree ..."` để chắc chắn là bản Windows.
