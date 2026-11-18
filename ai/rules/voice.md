# Quy tắc: đọc thành tiếng (giọng Andrew đa ngôn ngữ)

- Chỉ đọc thành tiếng khi người dùng yêu cầu rõ (ví dụ "đọc lên", "giải thích bằng giọng nói"). Không tự đọc khi chưa được yêu cầu.
- Giọng mặc định là `en-US-AndrewMultilingualNeural` (edge-tts, đọc được cả tiếng Việt lẫn tiếng Anh). Đọc bằng `pwsh ai/tools/speak.ps1 -Text '<nội dung>'` (hoặc `-Path <file txt>` cho đoạn dài). Script chặn đến khi đọc xong, nên chạy tuần tự từng đoạn.
- Cần internet và cài `pip install edge-tts`. Văn bản được gửi đến dịch vụ của Microsoft: không đọc nội dung nhạy cảm (credentials, token, dữ liệu cá nhân, mã nguồn bí mật). Nếu cần đọc nội dung như vậy, hỏi người dùng và dùng giọng offline (`Microsoft An` qua `System.Speech`, hoặc Piper).
- Khi được yêu cầu giải thích file (ví dụ plan `.md`) từng đoạn: chia theo heading hoặc đoạn, với mỗi đoạn viết phần giải thích ngắn trong chat rồi đọc đúng phần giải thích đó, xong mới sang đoạn tiếp theo. Dừng hỏi người dùng nếu họ muốn đi tiếp khi file dài.
- Văn bản đọc phải là lời nói tự nhiên: bỏ ký hiệu Markdown, bảng, đường dẫn dài, đoạn code và URL (nói tên file hoặc ý chính thay vì đọc từng ký tự). Mỗi lần đọc nên dưới khoảng 1000 ký tự.
- Không muốn chặn lượt trả lời (ví dụ chế độ giọng nói của skill `tutor`): thêm `-Background`. Script trả về ngay (khoảng 1 giây), giọng phát sau và xếp hàng sau đoạn đang đọc nên không chồng tiếng. Phải viết xong nội dung chữ trước khi gọi. Lỗi phát tiếng (ví dụ mất mạng) không về được cuộc hội thoại mà được ghi vào `speak-error.log` trong thư mục temp; thiếu `edge-tts` thì báo lỗi ngay.
- Đổi tốc độ bằng `-Rate '+20%'` hoặc `-Rate '-10%'`; đổi giọng bằng `-Voice` (ví dụ `en-US-AvaMultilingualNeural` nữ đa ngôn ngữ, `vi-VN-NamMinhNeural` nam tiếng Việt). Chỉ đổi khi người dùng yêu cầu.
