# Smooth: chắt lọc để dùng lại

Nguồn: `src/smooth` (fursonek/smooth, bản 0.6, GPL-3.0, upstream bên thứ ba, không push). Đọc từ `README.md` và `docs/DESIGN.md`; chưa đối chiếu từng dòng code. Mục đích: lấy những điều đáng học cho dự án Rust window của workspace, không chép code (GPL).

## 1. Smooth là gì
Shell thay thế taskbar, Start, Alt+Tab, quick settings cho Windows 11. Một file `smooth.exe` 4.2 MB bằng Rust, vẽ bằng compositor của Windows (không browser engine, không service, không account). RAM ~25-37 MB, CPU lúc rảnh 0.4-0.9% một core.

## 2. Kiến trúc crate (đáng bắt chước)
| Crate | Vai trò | Quy tắc |
|---|---|---|
| `motion` | spring, không dependency | dùng độc lập (MIT/Apache) |
| `shapes` | màu, palette, hình học | dùng độc lập |
| `compose` | glass, text, phần tử chuyển động nhỏ | không biết gì về shell |
| `core` | settings, ngày, search, parser, logic gán nút-cửa sổ | không có Windows, có test |
| `platform` | window, phím, âm thanh, media, mạng, notification, tray | không vẽ gì |
| `shell` | state, view, input, vòng lặp | gắn mọi thứ |

Ý chính: tách logic quyết định (testable, không phụ thuộc OS) khỏi lớp gọi OS. `core` và `platform` không lẫn nhau.

## 3. Năm nguyên tắc
1. Taskbar luôn khôi phục được: mọi thứ chạm taskbar viết sao cho process có thể chết ở dòng kế tiếp.
2. Không làm gì khi không có sự kiện: ngủ ở `GetMessageW`, không frame, không polling thứ có thể tự báo; thứ phải poll chỉ poll khi đang hiển thị.
3. Chuyển động do compositor làm: app chỉ nói đích đến, Windows chạy ở refresh rate từng màn hình.
4. Việc quyết định được mà không cần Windows thì nằm ở `core` và có test.
5. Không inject code vào process khác, không sửa file hệ thống, không cần admin.

## 4. Kỹ thuật đáng học
**Độ bền khi thay thành phần hệ thống**
- Ghi trạng thái cũ ra `taskbar.txt` trước khi ẩn; file tồn tại nghĩa là còn việc phải khôi phục.
- Process guard nhỏ (<1 MB), khởi động qua process trung gian thoát ngay để không nằm trong process tree (End process tree không giết được). Guard khôi phục taskbar, thử lại 10 phút nếu Explorer chết, và khởi động lại app sau crash (trừ khi chạy chưa tới 1 phút).
- Bắt `TaskbarCreated` để ẩn lại taskbar khi Explorer restart. Có `--restore` làm đường lui cuối.
- Ghi file bằng "ghi cạnh file cũ rồi swap", mất điện thì còn bản cũ hoặc mới. `config.toml` hỏng thì giữ lại thành `config.broken.toml`, giá trị sai tự rơi về mặc định.

**Vòng lặp và state**
- Window procedure chỉ ghi sự kiện vào queue; state đổi ở một chỗ nên một `App` mutable duy nhất không cần lock.
- Mỗi thay đổi có "topic" (một bit); surface chỉ vẽ lại nếu quan tâm bit đó. Danh sách dài vẽ theo dải gần vùng nhìn thấy.
- View là `fn(&mut Ui)` vừa vẽ vừa ghi lại vùng click, tên accessibility, phần cần chuyển động; hit-test, focus bàn phím, screen reader dùng chính bản ghi này nên không có cây widget lệch với hình.
- Việc chậm (file, mạng, icon, âm thanh, media) chạy thread riêng và trả lời bằng message. Việc hỏi Explorer có thread `taskbar` riêng, UI chỉ để lại yêu cầu rồi đi tiếp, Explorer không trả lời cũng không treo.
- Bài học đã trả giá: chờ bằng `GetMessageW` kèm timer (không dùng `MsgWaitForMultipleObjects`); `GetMessageW` xử lý sent message mà không return nên sự kiện ghi ở đó phải kèm một posted message; dispatcher queue controller phải sống bằng thread của nó; tick không đổi gì thì không được đụng compositor (mỗi lần đụng là một frame).

**Đồ họa và chuyển động**
- Mỗi màn hình có cặp cửa sổ: cửa sổ "showing" (không redirection bitmap, cho click xuyên qua) và cửa sổ "input" vô hình có region cắt theo island/panel. Nhờ vậy pill phình thành panel mà không resize cửa sổ nào.
- `Glass` = backdrop + tint + rim + shadow + content, tất cả gắn bằng expression vào 5 số (x, y, w, h, bo góc); spring chạy trên 5 số đó nên các phần không lệch nhau.
- Ba kiểu backdrop: live blur, wallpaper blur vẽ một lần (rẻ nhất mà vẫn giống glass), solid (cũng dùng khi Windows tắt transparency).
- Spring giữ mô hình chính xác của mình; khi bị ngắt thì lấy vị trí và vận tốc từ mô hình, không hỏi compositor (trả lời trễ một frame). Spring từ giá trị về chính nó thì không khởi động.
- Đặt giá trị tức thì bằng animation 1 ms (`glass::put`), vì stop animation rồi set giá trị đôi khi sai (compositor bỏ qua giá trị nó tưởng đã có).
- Đo thực tế: `Period` của spring animation Windows là `1/ω`, không phải chu kỳ dao động như tài liệu nói.
- Direct2D chạy trên WARP (software), vì ảnh nhỏ ít đổi và driver GPU làm RAM nhảy 31 → 110 MB. Mọi thứ trên device phải dựng lại được khi device mất.
- Icon lấy thẳng từ file; `IShellItemImageFactory` giữ icon 256×256 trong cache shell suốt đời process (48 MB cho ~230 app).
- Windows tắt animation thì giá trị nhảy thẳng, chỉ còn fade ngắn.

**Phím và tương tác**
- Keyboard hook nằm thread riêng, chỉ chạy state machine nhỏ (có test từng phím); hook không return đúng hạn thì Windows gỡ âm thầm. State machine đối chiếu với trạng thái phím thật vì release biến mất sau lock screen/hộp admin; release luôn đi cùng chỗ với press để Ctrl không kẹt.
- Win nhả mà không có phím khác thì Windows mở Start của nó, nên chèn một phím vô nghĩa. Game chạy có thể chặn phím: thử ở mỗi lần nhấn Win, hỏng thì shell tự làm thay (`Key::Native`).
- Trả bàn phím: ai khởi chạy việc gì phải báo `App::expect`; cửa sổ mới đầu tiên (hoặc nhấp nháy) được đưa lên trước; nếu bàn phím đã đi chỗ khác thì không làm gì.
- Dán từ clipboard là một khoảng chờ: bỏ vào clipboard, trả focus, chỉ nhấn Ctrl+V khi cửa sổ đã nhận focus một lúc và mọi phím đã nhả (Enter còn giữ sẽ gửi tin nhắn trong chat). Cửa sổ chạy admin thì chỉ copy.
- Kéo thả dùng thread riêng vì Windows chạy vòng lặp drag riêng đến khi nhả chuột; chỉ cho copy để chương trình khác không lấy file ra khỏi danh sách.
- Thanh tự ẩn là hàm thuần trên bốn trạng thái (`Side`: tất cả, chỉ pill, chỉ panel, không gì); sợi 2 pixel ở mép bắt con trỏ; fullscreen thì mép thuộc về app; lắng nghe cuối mỗi lần move thay vì mọi thay đổi vị trí.

**Tích hợp không chính thức**
- Tray: tạo cửa sổ `Shell_TrayWnd` đứng trước Explorer, đọc từng request rồi chuyển tiếp nguyên vẹn, nên Explorer luôn đồng bộ và nhận lại không gián đoạn. Parser chấp nhận mọi byte không panic. Tham khảo ManagedShell (Apache-2.0).
- Notification: đọc `wpndatabase.db` read-only bằng SQLite của Windows, chỉ khi kích thước/thời gian file và WAL đổi (hỏi API cho 50 notification tốn hơn mọi việc khác lúc rảnh).
- Agent T3 Code: mở `statev2.sqlite` read-only chỉ trong lúc một truy vấn (3 ms trên DB 1.2 GB), chỉ lấy tiêu đề và trạng thái. DB không hiểu được thì coi như không có.
- Gỡ cài đặt: ghép entry uninstall với app qua tên bỏ version, icon, thư mục; mơ hồ thì không đoán, dẫn tới *Installed apps*. App coi là xong khi entry biến mất, không dựa vào process kết thúc.
- Giới hạn plan AI chỉ đọc, không đăng nhập: gom nhiều nguồn về cùng cấu trúc account, trùng account thì lấy số mới hơn, account cũ quá một ngày thì bỏ. Có định dạng JSON tự khai báo (`name`, `windows[{label, used, of, resets_at, minutes}]`).

**Cập nhật an toàn**
- Chỉ kiểm tra bản mới sau 40 giây rồi mỗi 6 giờ, không tự cài. Bản hợp lệ: không draft/preview, số cao hơn, có `smooth.exe` kèm SHA-256.
- Tải thành `smooth.new.exe`, bắt buộc trả lời `--version` đúng bản đã thông báo; đổi tên chạy-được (exe đang chạy đổi tên được nhưng không ghi đè được); `smooth.old.exe --handover` theo dõi bản mới 20 giây, hỏng thì đổi tên lại. Hai thứ không được đổi: tên file release và đầu ra `--version`.
- Repo private thì hỏi `gh`, không bao giờ thấy token.

**Khả năng kiểm thử và gỡ lỗi**
- `--try` (chạy cạnh taskbar, không lấy phím), `--render <view> out.png [light] [lang] [scale] [wall]` vẽ một view bằng dữ liệu giả không cần cửa sổ, `--render layers` tách lớp để làm ảnh và phim, `SMOOTH_HOME` (hai bản chạy cùng lúc), `SMOOTH_SCREEN`, `SMOOTH_TEST=1` (không lấy focus/clipboard), example `probe` in ra những gì lớp platform thấy.

## 5. Quyết định cố ý loại bỏ
- Trợ lý chat: chưa trước 1.0.
- Tự cài update: shell không nên restart giữa chừng.
- Thay Win+Tab và virtual desktop: Windows không có API công khai.

## 6. Giới hạn đã biết
Chạy trên đúng một bản Windows (26300), chưa thử touch, IME, game exclusive fullscreen, ARM64. Pin, brightness laptop, Wi-Fi join chỉ thử bằng dữ liệu giả.

## 7. Cách dùng cho dự án này
- Bắt chước đầu tiên: tách `core` (logic, test) khỏi `platform` (gọi OS); guard process + file trạng thái trước khi đổi cái gì của hệ thống; `--render` bằng dữ liệu giả để test giao diện không cần cửa sổ; ghi file bằng swap.
- Chỉ lấy ý tưởng và kỹ thuật; không sao chép code vì GPL-3.0. `motion`, `shapes`, `compose` có dual license MIT/Apache-2.0 nên có thể dùng nguyên crate nếu cần (kiểm tra lại file license từng crate trước).
