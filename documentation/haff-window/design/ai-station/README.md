# Trạm AI góc trên trái: UI đã chốt

Chốt ngày 2026-12-30: bản **E** (vòng cung của B, nội dung của C), màu giống thẻ AI hiện tại. Bản đầu đã viết ở nhánh `feature/HW-3-ai-station` (chưa commit, chưa chạy thử); chỗ khác bản vẽ ghi ở [log HW-3](../../tasks/hw-3/log.md).

- Bản vẽ: <https://claude.ai/artifact/21ayfoq5VeXq1J7LDZr7no> (riêng tư), khung "E · ĐÃ CHỐT". A đến D là các bản đã loại.
- Bản sao trên máy này (không vào Git): `mockup-e.html` cạnh file này. Chỉ để đọc số đo, mở thẳng trong trình duyệt không chạy.
- Dự án: `src/Haff-Window`. Vẽ và chuyển động bằng Windows Composition; chỗ nào không được thì báo người dùng.

## Hình dạng (đơn vị DIP, gốc ở góc trên trái màn hình)

| Phần | Số đo |
|---|---|
| Nút H | Một phần tư hình tròn tại (0,0): 34×34 lúc nghỉ, 58×58 khi mở |
| Chấm lúc nghỉ | Mỗi phiên một chấm 12, nằm ngang trong thanh trên, tâm (46,17) (62,17) (78,17) (94,17) |
| Nút phiên | Tròn 58, góc trên trái tại (194,10) (171,77) (128,134) (70,174); nút **+** tại (2,195) |
| Đường cung | Bán kính 226, 2 px, độ mờ 45% |
| Khung nội dung | Tại (276,12), 580×610, bo góc 26, viền 1 px |

Trên màn hẹp, khung lúc mở đè lên đảo giữa ở cạnh trên (`top.rs` canh giữa, rộng tối đa 720): vẽ khung ở lớp trên.

## Hành vi

| Lúc | Thấy gì |
|---|---|
| Nghỉ | Nút H và các chấm trạng thái, gọn trong thanh trên (cao 34), không đè lên cửa sổ (đổi 30/12 theo yêu cầu sau khi chạy thử) |
| Thanh trên đang ẩn | Trạm cũng ẩn; chạm mép trên ở góc trái (34×2) thì mở |
| Rê chuột vào nút H hoặc chấm | Các nút bung theo cung, khung nội dung nở ra |
| Rê vào nút phiên | Sau 160 ms khung đổi sang phiên đó; bấm thì đổi ngay |
| Chuột rời ra | Đóng sau 600 ms; không đóng khi đã **Ghim** hoặc đang gõ trong ô nhắn |
| Bấm ✕ | Đóng và bỏ ghim |
| Bấm **+** | "Bạn muốn làm gì?": Hỏi Claude, Giao việc cho Codex, Ra lệnh cho máy, Dọn Downloads |

Khung nội dung từ trên xuống:

1. Đầu khung: chấm trạng thái, tên phiên, dòng phụ (AI, nguồn, thời gian), **Ghim**, **✕**.
2. Hội thoại: lời người dùng (phải), các bước AI đã làm, câu trả lời (trái). Phiên chờ đồng ý có nút làm và **Huỷ** ngay dưới câu hỏi.
3. Hàng nút: đang chạy có **Dừng**, **Chép**, **Ẩn phiên**; đã xong có **Chép**, **Dán đè**, **Chạy lại**; phiên kéo chữ thêm **Tóm tắt**, **Viết lại**.
4. Ô nhắn: gõ, đổi **Claude**/**Codex**, **Gửi**.

## Màu (`theme::CARDS_DARK` trong `crates/compose/src/theme.rs`)

| Dùng cho | Màu | Trường |
|---|---|---|
| Nền nút và khung | `#0c151b` | `card[0]` |
| Nền câu trả lời, ô nhắn | `#090f13` | `card[2]` |
| Nền lời người dùng | `#12222b` | `lit` |
| Viền | `#1d3542` | `line` |
| Chữ, đường cung | `#43c7d0` | `text` |
| Chữ phụ | `#327f87` | `older` |
| Xong, nút chính | `#00ffcc` | `done` |
| Đang chạy (viền nét đứt quay) | `#fb93e8` | `busy` |
| Chờ bạn | `#d0af43` | `ask` |
| Lỗi (chưa vẽ) | `#f5516a` | `failed` |
| Đã huỷ | `#6f8a94` | `off` |
| Chữ trên nút tô đầy | `#14151d` | `button` |

Giao diện sáng: dùng `CARDS_LIGHT` như thẻ hiện tại (suy ra, chưa vẽ).

## Hiệu ứng

| Tên | Thông số |
|---|---|
| Radial fan-out | 500 ms, `cubic-bezier(.34,1.56,.64,1)`, mỗi nút trễ thêm 40 ms |
| Spring pop (khung) | 500 ms, `cubic-bezier(.34,1.3,.64,1)`, trễ 80 ms, từ tỉ lệ 0,5 |
| Hover intent | 160 ms |
| Content fade | 250 ms |

Tắt chuyển động theo `animations_enabled()` và cờ `no_motion`.

## Haff chưa có, phải viết thêm

- **Gửi / hỏi tiếp:** Claude chạy `--no-session-persistence`, Codex `--ephemeral` (`crates/core/src/agent.rs`), mỗi lần một lượt.
- **Các bước AI đã làm:** phiên Claude Code ngoài Haff gửi `tool_name` qua `PostToolUse` (`outside.rs`), nhưng `Feed::outside` chỉ giữ lời mới nhất. Việc Haff tự chạy: chưa kiểm CLI trả được gì.
- **Lời người dùng:** `Item` (`crates/core/src/assist.rs`) giữ `request` làm tên, chưa giữ riêng đoạn chữ đầu vào.
- **Phiên ngoài Haff:** không đồng ý được từ Haff; Codex mở ngoài Haff không hiện.

## Chưa quyết

- Hơn 4 phiên: đề xuất lăn chuột để xoay cung, chưa vẽ.
- Kiểu cung tròn (E): **giữ** (quyết 2026-12-30), và khung trạm phải dùng được cho nhiều kiểu khác về sau.
- `Ctrl+Alt+T`, `Ctrl+Alt+C`: không đổi. Đọc code thấy kết quả hiện trong ô AI chứ không ở thẻ góc dưới, nên bỏ thẻ không ảnh hưởng (đề xuất trước đó, chuyển sang khung kết quả, dựa trên hiểu nhầm và không làm).

## Hướng 1: đảo trung tâm (chốt 2026-12-30, đã viết)

Gom phân mảnh AI. Bản vẽ cùng bảng thiết kế trên: ba khung "ĐÃ CHỐT · Hướng 1". Chỗ mục này khác các mục trên thì theo mục này.

| Phần | Quyết định |
|---|---|
| Đảo góc trên trái | Nơi xem và thao tác phiên AI; gõ thẳng trong đảo, đổi Claude/Codex, **Gửi**; **Lịch sử** là một tab |
| Đảo tự hé ra | Việc xong: hé ra, thu lại sau 6 giây. Chờ đồng ý: ở lại tới khi trả lời, kể cả khi thanh trên đang ẩn |
| Bộ nút dưới câu trả lời | Chép, Dán đè, Dịch, Tóm tắt, Sửa lỗi, Viết lại; đang chạy có **Dừng** |
| Kéo chữ | Giữ nguyên như hiện tại: cử chỉ, bốn ô, màu, hiệu ứng; **Hỏi AI** vẫn mở ô hỏi AI |
| Kết quả kéo chữ | Khung nhảy ra ở giữa, ngay trên thanh dưới (không hiện ở đảo): đoạn chữ gốc, kết quả, Dán đè, Chép, Tóm tắt, Sửa lỗi, Viết lại, ô "Hỏi tiếp về đoạn này…", **Esc** đóng |
| Gỡ | Thẻ AI góc dưới trái, nút Dịch cạnh logo, dòng "Haff đang làm…" ở đảo giữa trên, logo xoay khi AI chạy |
| Nút AI thanh dưới | Giữ, mở chính đảo |
| Mức dùng Claude, Codex | Vẫn ở thanh dưới |

## Kiểu thứ hai: C, đảo biến hình (thêm 30/12, dựng đúng bản vẽ cùng ngày)

Đổi trong Haff: Cài đặt Haff → "Kiểu trạm AI" (`cung tròn` mặc định, `đảo biến hình`); trong `config.toml` là `station = "island"`. Theo bản vẽ C: nền đen ở cả hai giao diện.

| Phần | Vị trí và cỡ |
|---|---|
| Viên đảo lúc nghỉ | Tại (6,3), cao 28, trong thanh trên: ô H tím, chấm mỗi phiên, câu tóm tắt ("1 chờ bạn", "2 đang chạy", "3 xong", "AI") |
| Đảo mở | 580×610, bo 30: hàng tab (tab chọn nền trắng) và "+ Mới"; dòng phụ với nút Ghim nhỏ; khung chat; hàng nút; ô nhắn |
| Khung chat | Câu của bạn bên phải màu tím, AI bên trái, dòng lệnh là thẻ nhỏ; 12 dòng trả lời, lăn chuột để xem tiếp |
| Hàng nút | Luôn có Chép, Dán đè, Dịch, Tóm tắt, Sửa lỗi, Viết lại, Dừng (mờ khi chưa dùng được), thêm Ẩn phiên hoặc Chạy lại khi có |
| Ô nhắn | Gõ thẳng; nút tên AI đổi Claude/Codex; **Gửi** hoặc Enter |
| Thanh trên đang ẩn | Viên đảo ẩn; chạm mép trên góc trái thì mở |

| Hiệu ứng | Lúc nào |
|---|---|
| Shape morph | Viên đảo nở lò xo thành khung, và co ngược lại khi đóng (360 ms) |
| Content fade | Nội dung hiện sau, mờ đi khi đóng, đổi khi chọn phiên khác |
| Dot pulse | Chấm của phiên đang chạy co giãn mỗi 1 giây |

Chưa có so với bản vẽ: đổ bóng, nhiều thẻ bước công cụ.

### Đã viết (2026-12-30, nhánh `feature/HW-3-ai-station`, chưa commit, chưa xem trên màn hình)

| Phần | Cách chạy |
|---|---|
| Khung kết quả kéo chữ | Giữa, trên thanh dưới; đóng bằng ✕ hoặc Esc; Chép, Dán đè xong tự đóng; bấm nút làm tiếp thì kết quả mới hiện ngay trên khung |
| Gõ trong trạm | Bấm ô nhắn để lấy bàn phím; Esc đóng trạm và trả bàn phím; bấm sang cửa sổ khác thì trạm đóng (trừ khi ghim), chữ đang gõ được giữ |
| Hỏi tiếp một phiên | Gửi kèm câu trả lời trước làm ngữ cảnh, vì AI ở đây không giữ cuộc trò chuyện; thành một phiên mới |
| Phiên mới | **Hỏi** (câu hỏi), **Ra lệnh cho máy** (ra lệnh), **Giao việc cho Codex** (mở ô AI để xác nhận), **Dọn Downloads** |
| Nút AI thanh dưới | Mở trạm và gõ ngay; bấm lần nữa thì đóng |
| Lịch sử | Tab trong trạm (9 dòng mới nhất, Chạy lại, Hoàn tác, Xoá lịch sử); chuột phải nút AI mở thẳng tab này |

Khác bản chốt: ô "Hỏi tiếp về đoạn này…" trên khung kết quả mở ô AI, chưa gõ ngay trên khung; lúc khung đang hiện, phím Esc thuộc về Haff.

Mất theo thẻ góc dưới: vuốt thẻ để bỏ; kéo thẻ thả vào nút AI để hỏi về nó; khung đọc toàn văn có lật trang (nay lăn chuột trong trạm); lọc lịch sử theo trạng thái; lịch sử cũ hơn 9 dòng.

### Thêm một kiểu trạm mới

1. Thêm biến thể vào `StationLook` và `ALL`, `name`, `label` (`crates/core/src/config.rs`).
2. Số đo của kiểu đó: `crates/core/src/station/<tên>.rs`.
3. Phần vẽ: `crates/shell/src/station/<tên>.rs`, cài `Face` (`rows`, `paint`, `hide`; `fold` nếu có chuyển động đóng), vẽ trên lớp riêng của nó.
4. Thêm `mod` và một dòng trong `build` (`crates/shell/src/station.rs`).

Mở, đóng, rê chuột, ghim, tin mới và nội dung phiên nằm ở `crates/core/src/station.rs`; thẻ tin mới dùng chung (`station/news.rs`), kiểu mới chỉ đưa màu.
