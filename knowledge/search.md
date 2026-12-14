# Search (ripgrep)

## K-search-001 · ripgrep bỏ qua thư mục bị .gitignore
- Điều cần biết: ripgrep (và công cụ search dựa trên nó) mặc định bỏ qua file khớp `.gitignore` khi duyệt đệ quy, nên repo con nằm trong thư mục bị `.gitignore` của repo cha sẽ không được search khi chạy từ gốc. Truyền thẳng đường dẫn repo con làm path, hoặc dùng `--no-ignore`.
- Khi nào dùng: search từ gốc không ra kết quả trong repo con, nested repo, thư mục bị ignore.
- Bằng chứng: https://github.com/BurntSushi/ripgrep/blob/master/GUIDE.md#automatic-filtering; tái lập trong session 3dcdb888 (search từ gốc bỏ sót repo con, search từng repo con thì ra).
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-14
