# Quy tắc: code SOLID, ngắn gọn, dễ đọc

Áp dụng cho mọi code mới hoặc sửa (ngôn ngữ chính của project). Mục tiêu: người khác đọc lướt một lần là hiểu code làm gì. Chi tiết cú pháp, đặt tên: skill coding-standards của project nếu có (trong thư mục `projectSkillsDir` của `ai/project.json`).

## Trước khi viết

- Đọc 2-3 file cùng loại trong repo và bắt chước cách tổ chức, đặt tên, mức độ trừu tượng. Dùng lại helper, service, extension đã có; không viết lại thứ đã tồn tại.
- Chỉ viết đúng thứ yêu cầu cần. Không thêm tham số, interface, option, lớp cơ sở "để sau này dùng" (YAGNI).
- Chỉ tách interface/abstraction khi có từ hai cài đặt thật sự, hoặc cần để test/đổi hạ tầng (DB, HTTP, file, giờ hệ thống). Một lớp một cài đặt, không ai thay thế: không cần interface.

## Giới hạn cứng (vượt thì tách trước khi báo xong)

- Một hàm: tối đa khoảng 20-30 dòng, một mức trừu tượng, một việc. Tên hàm là một động từ rõ nghĩa; nếu phải dùng "And"/"Or" trong tên thì hàm đang làm hai việc.
- Tối đa 3-4 tham số; nhiều hơn thì gom thành một đối tượng có tên (record/options).
- Lồng `if`/`foreach` tối đa 2 cấp. Dùng guard clause và `return` sớm thay vì `else` lồng nhau.
- Một lớp: một lý do để thay đổi; constructor quá khoảng 5 dependency là dấu hiệu lớp ôm quá nhiều việc.
- Không lặp: đoạn giống nhau xuất hiện lần thứ ba thì rút ra hàm (lần hai chỉ cân nhắc).

## SOLID, hiểu theo cách kiểm tra được

- **S**: mô tả lớp/hàm trong một câu không có chữ "và". Điều khiển luồng (controller, handler) khác với quy tắc nghiệp vụ, khác với truy cập dữ liệu/IO. Không để controller chứa logic nghiệp vụ hoặc truy vấn.
- **O**: thêm biến thể mới (loại provider, loại tính giá) bằng cách thêm lớp/đăng ký mới, không sửa chuỗi `if`/`switch` ở nhiều nơi. Chuỗi `switch` theo type lặp ở nhiều chỗ là dấu hiệu cần đa hình hoặc bảng ánh xạ.
- **L**: lớp con/cài đặt không ném `NotSupportedException`, không thu hẹp hợp đồng của interface. Cần làm vậy thì interface sai, hãy tách nhỏ nó.
- **I**: interface nhỏ, theo nhu cầu của người gọi. Không bắt client phụ thuộc phương thức nó không dùng.
- **D**: lớp nghiệp vụ phụ thuộc vào abstraction, nhận qua constructor. Không `new` dịch vụ hạ tầng bên trong logic, không service locator, không static state ẩn. Lớp `Domain` không tham chiếu `Infrastructure`.

## Dễ đọc

- Tên nói rõ ý định (`remainingBudget`, không `tmp`, `data`, `x`). Không viết tắt khó đoán. Bool đặt là câu hỏi (`isExpired`, `hasQuota`).
- Điều kiện phức tạp đặt tên bằng biến hoặc hàm (`var canRetry = attempt < max && !isFatal;`).
- Không số/chuỗi "ma thuật" lặp lại: dùng hằng, enum, hoặc cấu hình.
- Ưu tiên code tự giải thích. Comment chỉ giải thích "vì sao" (theo skill coding-standards của project), không nhắc lại "làm gì". Cần comment để hiểu một khối thì thường nên tách khối đó thành hàm có tên.
- Không để lại code chết, đoạn comment-out, `using` thừa, TODO không có chủ.
- Xử lý lỗi rõ ràng: không `catch` rồi nuốt; không `catch (Exception)` trừ ở biên (middleware, worker loop) kèm log.

## Khi sửa code có sẵn

- Chỉ refactor trong phạm vi đang chạm tới. Không tái cấu trúc rộng ngoài yêu cầu; nếu thấy vấn đề lớn ở chỗ khác, báo lại thay vì tự sửa.
- Giữ hành vi cũ. Tách refactor khỏi thay đổi logic khi có thể.

## Tự kiểm trước khi báo xong

Đọc lại diff của chính mình như người review và trả lời, sửa nếu có "không":

1. Hàm nào dài quá hoặc lồng quá 2 cấp chưa? Đã dùng guard clause chưa?
2. Mỗi lớp/hàm mới có đúng một trách nhiệm không?
3. Có abstraction nào chỉ có một cài đặt và không cần cho test không (nếu có thì bỏ)?
4. Có đoạn trùng, tên mơ hồ, magic value, code chết không?
5. Người mới đọc có hiểu mà không cần hỏi lại không?

Trong báo cáo cuối, nêu một dòng: đã áp dụng/bỏ qua điểm nào của rule này và vì sao nếu bỏ qua.
