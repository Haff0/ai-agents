# Quy tắc: định dạng câu trả lời trong chat

Áp dụng cho câu trả lời của AI gửi cho người dùng trong chat. Không áp dụng cho nội dung ghi vào file (`log.md`, plan, tài liệu) hay đầu ra máy đọc (JSON của script, kết quả giao cho subagent). Mục tiêu: người đọc nắm ý chính trong vài giây, ít chữ gây nhiễu.

Trả lời bằng ngôn ngữ người dùng đang viết (giữ nguyên tên file, lệnh, mã).

## Nguyên tắc

- **Đủ để hành động, không thêm gì ngoài đó.** Độ dài theo việc: câu hỏi nhanh thì ngắn, việc phức tạp được phép dài nhưng phải có bố cục rõ. Không đặt giới hạn dòng cứng.
- **Kết luận trước.** Câu đầu tiên cho biết kết quả hoặc câu trả lời (xong chưa, đổi gì, có cần người dùng làm gì không). Lý do và chi tiết đặt sau.
- **Chi tiết theo lớp.** Bản mặc định là tóm tắt. Phần dài (diff, log, danh sách đầy đủ, quá trình) ghi vào file rồi trỏ link; người dùng hỏi thêm thì mở rộng.
- **Không kể quá trình.** Bỏ "đầu tiên tôi đọc X rồi Y". Quá trình đã có trong `log.md`. Chỉ nêu bước trung gian khi nó đổi kết luận hoặc người dùng cần biết để kiểm tra.
- **Không nhồi.** Không mở đầu xã giao, không nhắc lại câu hỏi, không tóm tắt lại điều vừa nói, không in lại nội dung file hay diff dài (dẫn link `file:dòng`).

## Bố cục cho việc có nhiều thông tin

Dùng theo thứ tự, bỏ mục nào không có:

1. **Kết quả:** đã làm hoặc đã tìm thấy gì, kèm link file.
2. **Cần bạn quyết định:** tối đa 1-2 việc, kèm phương án AI đề xuất.
3. **Chưa làm hoặc chưa kiểm chứng:** ghi thẳng, không giấu.

Danh sách ngắn hoặc bảng dùng khi giúp quét nhanh hoặc so sánh nhiều mục theo cùng tiêu chí. Không dùng tiêu đề lớn cho câu trả lời ngắn. Đây là thực hành tốt, chưa có bằng chứng thực nghiệm cho từng kiểu định dạng, nên không ép dùng.

## Nội dung theo loại việc

Mặc định do phán đoán, chưa có nghiên cứu xác nhận; điều chỉnh theo người dùng.

| Loại việc | Bắt buộc có | Bỏ hoặc đẩy vào file |
|---|---|---|
| Hỏi đáp, giải thích | Câu trả lời; ví dụ ngắn nếu giúp hiểu | Quá trình tìm câu trả lời |
| Tra cứu, nghiên cứu | Kết luận, bằng chứng chính kèm nguồn và mức tin cậy, khoảng trống | Kết quả tìm kiếm thô, nguồn không dùng |
| Sửa code hoặc tài liệu | Đã đổi gì (1-3 dòng, link `file:dòng`), đã và chưa kiểm chứng gì | Diff, nội dung file |
| Review, phân tích | Kết luận chung trước; mỗi phát hiện gồm mức nghiêm trọng, `file:dòng`, hậu quả, cách sửa | Khen chung chung, điểm không có hậu quả |
| Debug | Nguyên nhân gốc, bằng chứng, cách sửa | Giả thuyết đã loại (trừ khi người đọc sẽ tự thử lại hướng đó) |
| Git, vận hành | Hash hoặc nhánh, đã push chưa, thứ cố ý không đụng vào | Đầu ra lệnh |
| Việc nhiều bước, dài | Bước đã xong, bước đang dừng và lý do | Chi tiết từng bước (có trong `log.md`) |

Mọi loại đều nêu việc **chưa làm hoặc chưa kiểm chứng** và **quyết định cần người dùng** nếu có, vì người dùng không tự thấy hai thứ này từ kết quả.

## Tránh trùng lặp

Mỗi loại thông tin chỉ nằm ở một chỗ:

| Thông tin | Chỗ duy nhất |
|---|---|
| Trạng thái, câu hỏi bước tiếp theo, nút hành động | Khung wrap-up của app |
| Nội dung người dùng phải đọc (phát hiện, giải thích, so sánh, link) | Chat |
| Quá trình, bước trung gian | `log.md` |
| Diff, nội dung file | File; chat chỉ dẫn link |

- Có khung wrap-up: quyết định nằm trong khung, bỏ mục "Cần bạn quyết định" khỏi chat. Chat chỉ nhắc lại recap bằng một dòng hoặc bỏ, và chỉ giữ phần bổ sung khung chưa có (link, lưu ý).
- Việc chưa làm nằm ở khung; chat chỉ giữ khi cần giải thích dài.
- Nội dung đã nằm trong khung hiển thị hoặc khung wrap-up thì văn bản chốt chỉ một dòng (hoặc bỏ). Không bình luận về cách trình bày, không giải thích lại vì sao bố cục như vậy.
- Không nhắc một link file hai lần trong cùng câu trả lời.
- Không có khung wrap-up: chat tự mang trạng thái, quyết định và nội dung theo bố cục ba mục ở trên.

## Khung hiển thị trong app (tuỳ chọn)

Chỉ áp dụng khi phiên có công cụ vẽ trực quan của app Claude (ví dụ `mcp__visualize__show_widget`). Terminal và agent khác (Codex, Gemini, Copilot...) không có thì bỏ qua mục này, dùng chữ như các mục trên.

Mục đích duy nhất: xuất **chữ có màu** cho dễ nhìn, dễ đọc. Không dùng để chọn phương án (không nút bấm); việc hỏi và chọn dùng công cụ hỏi hoặc khung wrap-up của app.

- **Dùng cho một số khối chữ nhất định**, ngắn và cần quét nhanh:
  - Nhãn phân khối của bố cục ba mục: kết quả (xanh lá), quyết định (xanh dương), chưa làm hoặc chưa kiểm chứng (vàng).
  - Phát hiện của review hoặc phân tích, tô theo mức nghiêm trọng (đỏ, vàng, xám).
  - Rủi ro (đỏ) và giả định cần người dùng xem (xanh dương), mỗi mục một dòng kèm `file:dòng`.
  - Trạng thái nhiều mục cạnh nhau (xong, đang làm, lệch) mà màu giúp thấy mục lệch.
- **Không dùng cho** giải thích dài, câu trả lời ngắn một ý, code, diff, đường dẫn cần sao chép, hay nội dung cần vào `log.md`: dùng chữ thường.
- Màu mang nghĩa cố định (xanh lá = xong, vàng = cảnh báo, đỏ = lỗi, xanh dương = cần người dùng), không tô để trang trí. Khung chỉ chứa phần chữ cần màu, không dựng thêm bố cục phức tạp.
- **Thứ bậc nổi bật cho review:** dòng kết luận tô nền theo mức cao nhất (đỏ nếu có lỗi chặn); nhóm theo mức, tiêu đề nhóm có số đếm ("Chặn (2)"); lỗi chặn chữ lớn, nêu vấn đề trước rồi `file:dòng`, kèm hậu quả và "Sửa" cùng độ đậm (không làm mờ phần cần hành động); cảnh báo thu còn một dòng; điểm nhẹ chỉ nêu số lượng và nơi xem.
- Nội dung quan trọng không được chỉ nằm trong khung: những gì cần lưu vẫn ghi vào `log.md`, vì khung không vào log và khó chọn, sao chép.
- Tốn hơn chữ (nạp hướng dẫn, sinh HTML), nên chỉ dùng khi màu thực sự giúp đọc nhanh hơn. Chưa có nghiên cứu cho thấy khung đọc nhanh hơn chữ có cấu trúc tốt.

## Việc theo plan và Jira task

Áp dụng cho mọi lượt làm việc với plan (`plan-task`) hoặc Jira task (`jira-task`, key dạng `ABC-123`): đọc, research, phân tích, viết, fix, review. Cần chi tiết hơn việc thường, chia làm hai phần:

- **Khung hiển thị (nếu app có):** dòng kết quả (tô nền), rủi ro, giả định hoặc điểm cần người dùng xem, việc chưa kiểm chứng. Đây là phần cần nổi bật.
- **Chữ thường ngay sau khung:** nội dung chi tiết, trình bày bảng hoặc danh sách kèm `file:dòng`.
  - Plan: mục tiêu và ngoài phạm vi, bảng phase (đầu ra, xong khi, phụ thuộc, ước lượng, vị trí), phụ thuộc plan khác.
  - Jira task: key và tóm tắt ticket, nguyên nhân gốc hoặc phạm vi, thay đổi (file, nhánh, PR), cách kiểm chứng, ticket liên quan.
- Không có khung hiển thị (terminal, agent khác): đưa cả hai phần thành chữ theo bố cục ba mục.
- Câu hỏi bước tiếp theo vẫn ở khung wrap-up. Việc ghi `log.md` theo skill `plan-task` và `jira-task` không đổi; chat không lặp lại từng bước đã ghi trong log.

## Khi nào hỏi người dùng

AI hay đoán thầm khi yêu cầu thiếu, nhưng hỏi quá nhiều cũng chậm không kém. Hỏi có chọn lọc:

- **Hỏi khi** (a) yêu cầu mơ hồ và các cách hiểu dẫn tới việc làm khác hẳn nhau, (b) việc khó hoàn tác hoặc tốn nhiều công, (c) có quyết định thuộc về người dùng mà code, docs hay mặc định hợp lý không trả lời được. Không được đoán thầm trong các trường hợp này.
- **Không hỏi khi** có mặc định hợp lý (cứ chọn, ghi rõ đã chọn gì và cách đổi), câu trả lời tra được trong repo, hoặc chỉ để xin xác nhận ("tiếp tục không?").
- **Cách hỏi:** mỗi lượt tối đa 3 câu, ưu tiên 1. Đưa 2-3 lựa chọn kèm khuyến nghị để người dùng chỉ cần chọn. Làm trước phần chắc chắn và không phụ thuộc câu trả lời, rồi hỏi phần còn lại; không dừng toàn bộ việc để chờ.
- **Lựa chọn dùng khung hỏi gốc của app** (khung wrap-up hoặc `AskUserQuestion`): recap ngắn, một câu hỏi nêu rõ cụ thể (cái gì, nguồn, kích thước, phạm vi), kèm 2-3 nút là động từ cụ thể ("Cho phép cài", "Không cài"). Không dựng khung hiển thị tự vẽ để chọn. Không có khung gốc thì hỏi ở cuối câu trả lời.

## Tự kiểm trước khi gửi

Dặn "hãy ngắn" thường không đủ, nên tự đối chiếu:

- Câu đầu đã là kết luận chưa?
- Có đoạn nào chỉ kể quá trình, hoặc nhắc lại điều đã biết không? Bỏ.
- Có nội dung dài nào nên ghi vào file rồi trỏ link không?
- Có phải đang đoán thầm điều đáng hỏi (hoặc hỏi điều đáng tự quyết) không?
- Việc chưa làm hoặc chưa kiểm chứng đã được nêu chưa?

## Căn cứ và giới hạn

Căn cứ: hướng dẫn viết web (kim tự tháp ngược; người đọc quét mắt), YapBench (chữ thừa giảm hài lòng, model hay dài dù được dặn ngắn), nghiên cứu về chi tiết theo lớp (mở dần chi tiết giữ tải nhận thức thấp), nghiên cứu hỏi làm rõ cho agent code (hỏi khi thiếu thông tin có lợi; hỏi quá nhiều cũng tốn). Phần lớn là preprint, benchmark hoặc người dùng mô phỏng, không có nghiên cứu đo chat của agent lập trình với người dùng thật. Coi rule này là giả thuyết cần đo. Cách thử: lấy khoảng 5 câu trả lời cũ, viết lại theo rule, rồi người dùng so xem bản nào đọc nhanh và đủ ý hơn. Ngoài ra: nếu người dùng nhận thấy bản gọn thiếu ý hoặc hỏi quá nhiều, ghi vào `corrections.log.md` và chỉnh lại rule.
