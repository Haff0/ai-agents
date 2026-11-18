---
title: "AI Documentation Playbook — Viết và tái cấu trúc tài liệu theo nhu cầu đọc"
version: "1.0"
updated: "2026-10-27"
language: "vi"
audience: ["AI coding assistants", "software engineers", "technical writers", "architects"]
purpose: "Chọn phương pháp tổ chức và viết tài liệu kỹ thuật theo nhu cầu, giữ nguyên tính chính xác và khả năng truy vết."
---

# AI Documentation Playbook

> **Mục tiêu:** Giúp người đọc **tìm đúng thông tin, hiểu nhanh phần cần thiết và đào sâu khi muốn**, thay vì phải đọc mọi file từ đầu đến cuối.
>
> **Dành cho AI:** Khi người dùng yêu cầu viết, tối ưu hoặc chia nhỏ tài liệu thiết kế phần mềm, **hãy thực hiện quy trình ở mục 2, chọn phương pháp theo mục 1, tuân thủ các quy tắc ở mục 3 và tự kiểm tra theo mục 6**. Không áp dụng tất cả phương pháp một cách máy móc.
>
> **Nguyên tắc nền tảng:** Tối ưu *đường đi đến thông tin*, không chỉ tối thiểu hóa số chữ hoặc số file. Không làm thất lạc contract, ràng buộc, ngoại lệ, cảnh báo vận hành và lý do quyết định.

## 1. BẢNG CHỌN PHƯƠNG PHÁP — BẮT ĐẦU TỪ ĐÂY

**AI: Xác định nhu cầu nổi bật nhất, chọn một phương pháp chính và tối đa hai phương pháp phụ nếu thật sự cần.**

| Nếu vấn đề của người đọc là… | **Ưu tiên phương pháp** | AI cần làm ngay | Bằng chứng |
|---|---|---|---|
| **Không biết đọc file nào trước** | **Overview + bản đồ liên kết** | Viết `README.md`/`docs/index.md`: hệ thống làm gì, sơ đồ tổng quan, lối đi theo nhiệm vụ | [E3], [E1] |
| **Khó tìm thông tin trong nhiều file dài** | **Task-based Chunking** | Chia theo câu hỏi hoặc nhiệm vụ như *Thanh toán lỗi xử lý thế nào?*, không chia theo số trang | [E2] |
| **Chỉ cần câu trả lời nhanh, không muốn thấy mọi chi tiết** | **Progressive Disclosure** | Đặt kết luận, ví dụ, bước chính trước; chi tiết nâng cao ở phần/link tùy chọn | [E4], [E1] |
| **Người mới cần học từ đầu** | **Tutorial (Diátaxis)** | Tạo bài hướng dẫn đi từ kết quả nhỏ nhất đến chạy thành công | [P1], [E1] |
| **Người có kinh nghiệm cần làm một tác vụ** | **How-to (Diátaxis)** | Viết các bước, lệnh, điều kiện và xác minh kết quả; bỏ lý thuyết dài | [P1] |
| **Cần tra API/config/schema chính xác** | **Reference (Diátaxis)** | Tạo mục tra cứu theo endpoint, tham số, giá trị mặc định, lỗi, ví dụ | [P1] |
| **Muốn hiểu vì sao thiết kế như vậy** | **Explanation + ADR** | Tách phần lý giải; với quyết định lớn dùng một ADR có bối cảnh, lựa chọn, hệ quả | [P1], [P3] |
| **Sơ đồ có quá nhiều ô, mũi tên** | **C4 + sơ đồ luồng chuyên biệt** | Vẽ Context → Container; chỉ mở Component/Code nếu cần; tách một luồng ra sơ đồ riêng | [P2], [E6] |
| **Xem sơ đồ nhưng phải đảo mắt để đọc chú giải** | **Integrated labels + Signaling** | Đặt nhãn sát thành phần/mũi tên, làm nổi bật đường đi chính, giảm chi tiết không liên quan | [E5], [E7] |
| **Phải chuyển qua lại quá nhiều file để hiểu một luồng** | **Giảm phân mảnh + giữ ngữ cảnh tại chỗ** | Gộp các bước phụ thuộc mạnh trong một trang flow; liên kết đến reference thay vì sao chép | [E6], [E5] |

**Ký hiệu bằng chứng:** `[E#]` = nghiên cứu thực nghiệm/tổng quan khoa học; `[P#]` = framework/quy ước thực hành có nguồn chính thức, **không mặc định là bằng chứng nhân quả**. Xem mục 7.

## 2. QUY TRÌNH BẮT BUỘC CHO AI

### Bước A — Khảo sát trước khi sửa

1. Xem danh sách file hiện có, README, diagram, ADR, API specification và các liên kết nội bộ.
2. Xác định đối tượng đọc: người mới, người phát triển tính năng, vận hành/SRE, người duyệt kiến trúc, hay người chỉ tra cứu.
3. Liệt kê **3–7 câu hỏi/nhiệm vụ thực tế** mà người đọc cần trả lời. Nếu người dùng chưa nói rõ, suy ra từ dự án và đánh dấu là *giả định*; không bịa nghiệp vụ.
4. Kiểm kê nội dung bắt buộc giữ: kiến trúc, luồng chính, luồng lỗi, API contract, ràng buộc bảo mật, performance, cấu hình, migrations, data ownership, trade-off.
5. Đánh dấu phần lặp, lỗi thời, không rõ chủ sở hữu hoặc không có nguồn xác minh. **Không tự xóa phần có vẻ lỗi thời khi chưa có căn cứ.**

### Bước B — Chọn cách tổ chức

1. Dùng **bảng ở mục 1** để chọn cách tổ chức chính theo nhu cầu.
2. Chọn đơn vị chia tách là **câu hỏi, luồng công việc, trách nhiệm của thành phần hoặc quyết định** — không dùng tiêu chí “cứ N dòng là một file”.
3. Luôn duy trì một **điểm vào** (`README.md` hoặc `docs/index.md`) và liên kết hai chiều khi hữu ích.
4. Giữ đủ ngữ cảnh tại nơi đọc: mục đích, tiền điều kiện, đầu vào/đầu ra, kết quả mong đợi. Không ép người đọc mở 5 file chỉ để hiểu một quy trình.
5. Chỉ dùng C4 cấp Component/Code khi giải đáp một câu hỏi thực sự; **không cần đủ bốn cấp**.

### Bước C — Viết hoặc tái cấu trúc

1. Đưa **một câu trả lời ngắn hoặc kết luận** lên đầu mỗi trang.
2. Dùng tiêu đề có nghĩa: `Xử lý thanh toán thất bại` thay vì `Thiết kế phần 3`.
3. Viết phần **cần làm/luồng chính** trước; đặt giải thích sâu, phương án thay thế và các trường hợp hiếm ở các mục sau.
4. Mỗi thuật ngữ, sơ đồ, bảng và ví dụ phải phục vụ một câu hỏi; sơ đồ ghi nhãn các kết nối quan trọng.
5. Tạo liên kết đến file nguồn sự thật (source of truth). Không nhân bản một API contract hoặc cấu hình ở nhiều nơi nếu có thể liên kết.
6. Nếu môi trường hỗ trợ `<details>`, có thể dùng để ẩn thông tin nâng cao; nếu không, dùng heading và link đến mục `Chi tiết`. **Không ẩn cảnh báo bắt buộc, điều kiện bảo mật hoặc bước cần cho tác vụ.**
7. Nếu xuất sơ đồ bằng Mermaid/PlantUML/Structurizr, ưu tiên lưu **mã nguồn sơ đồ có thể sửa và review**, không chỉ ảnh chụp.

### Bước D — Kiểm tra và báo cáo

1. Kiểm tra mọi liên kết, anchor, đường dẫn tương đối và cú pháp code/diagram.
2. So sánh tài liệu mới với bản cũ: không mất luồng lỗi, constraints, status, API/schema, điều kiện vận hành.
3. Thử 3 bài kiểm tra: **(a)** người mới xác định được điểm bắt đầu; **(b)** tìm được thông tin để hoàn thành một tác vụ; **(c)** truy lại được lý do một quyết định.
4. Nếu có thể, đo: **thời gian tìm**, **độ chính xác câu trả lời**, **số lần chuyển trang/file**. Đây là *đề xuất đo lường nội bộ*, không phải tiêu chuẩn khoa học phổ quát.
5. Trả về: **vấn đề phát hiện → phương pháp đã chọn → file tạo/sửa → điều gì được giữ nguyên → nội dung chưa xác minh**.

## 3. QUY TẮC VIẾT ĐỂ NGƯỜI VÀ AI ĐỀU DỄ ĐỌC

### Phải làm

- **Answer-first:** phần đầu trả lời “Trang này dùng để làm gì?” và “Khi nào cần đọc?”.
- **One page, one main job:** một trang có một mục đích chính, nhưng có thể chứa đủ các bước liên quan để hoàn thành công việc.
- **Scannable:** tiêu đề diễn đạt câu hỏi, đoạn ngắn, bảng chỉ dùng khi so sánh rõ ràng, code block có ngôn ngữ, lệnh và kết quả xác minh.
- **Source of truth:** chỉ định nguồn chuẩn cho mỗi hợp đồng kỹ thuật; nơi khác link đến nguồn đó.
- **Explicit status:** phân biệt `Proposed`, `Accepted`, `Deprecated`, `Superseded`, `Unknown` cho quyết định; phân biệt hiện trạng với kế hoạch tương lai.
- **Traceability:** mọi khẳng định kỹ thuật quan trọng phải truy được đến source code, config, test, RFC, issue hoặc quyết định tương ứng nếu sẵn có.
- **Graceful depth:** người đọc vội xem overview; người triển khai có đủ hướng dẫn; người đánh giá có thể xem giải thích/ADR/reference.

### Không làm

- Không cắt theo `500 từ/file`, `50 dòng/file`, hoặc `1 trang/file` như một **quy luật khoa học**; đó chỉ có thể là heuristic tùy dự án.
- Không thay tài liệu chính xác bằng vài câu tóm tắt làm mất edge cases, failure modes hay hành vi API.
- Không vẽ một siêu-sơ-đồ bao gồm cả business workflow, hạ tầng, database và chi tiết code trừ khi chính câu hỏi cần nó.
- Không dùng click-to-expand cho bước bắt buộc để hoàn thành nhiệm vụ.
- Không tạo trang chỉ có 1–2 dòng và bắt người đọc nhảy liên tục giữa nhiều trang.
- Không tự tạo quyết định kiến trúc, con số benchmark, quan hệ giữa các service hoặc tài liệu tham chiếu không có thật.

## 4. CÁC RECIPE — KHI NÀO DÙNG VÀ LÀM NHƯ THẾ NÀO

### Recipe 1 — Task-based Chunking (ưu tiên khi khó tìm thông tin)

**Kích hoạt:** File quá dài hoặc nhiều file nhưng câu hỏi đơn giản không tìm được chỗ trả lời.

1. Liệt kê câu hỏi thường gặp; ví dụ: `Đơn hàng được tạo thế nào?`, `Retry thanh toán có an toàn không?`, `Refund thay đổi trạng thái nào?`.
2. Gom **nội dung cần để trả lời cùng một câu hỏi** vào một trang có ngữ cảnh hoàn chỉnh.
3. Giữ mọi chi tiết cấu hình/API ở `reference/`; trang luồng chỉ link tới mục liên quan.
4. Viết `docs/index.md` chứa đường dẫn theo nhiệm vụ, không liệt kê filename vô nghĩa.

**Lưu ý bằng chứng:** Nghiên cứu kiến trúc phần mềm chỉ ra tính hữu ích của các cụm thông tin dựa trên nhiệm vụ; không chứng minh chia file càng nhỏ càng tốt. **[E2]**

### Recipe 2 — Progressive Disclosure (ưu tiên khi người đọc cần câu trả lời nhanh)

**Kích hoạt:** Phần chính bị chôn trong các đoạn giải thích dài.

1. Mở đầu bằng **TL;DR: 2–4 câu**.
2. Kế tiếp là kết quả, sơ đồ tối thiểu hoặc 3–7 bước chính.
3. Đặt mục `Tại sao?`, `Ngoại lệ`, `Chi tiết triển khai` hoặc link riêng phía sau.
4. Giữ bước quan trọng, cảnh báo an toàn, tiền điều kiện **hiển thị ngay**.

**Lưu ý bằng chứng:** Casdoc ghi nhận người tham gia sử dụng chú giải tương tác, nhưng không cho phép kết luận mọi tài liệu dạng ẩn/mở đều giúp hiểu nhanh hơn. **[E4]**

### Recipe 3 — Diátaxis (ưu tiên khi nhiều loại nhu cầu bị trộn chung)

**Kích hoạt:** Một file vừa dạy người mới, vừa chứa API reference, vừa giải thích lý thuyết, vừa là hướng dẫn vận hành.

- `tutorials/`: người mới **học** bằng cách thực hành một ví dụ hoàn chỉnh.
- `how-to/`: người làm việc muốn **hoàn thành tác vụ**; gồm điều kiện, bước, kiểm tra, cách phục hồi.
- `reference/`: người đọc muốn **tra cứu thông số chính xác**; đầy đủ và trung lập.
- `explanations/`: người đọc cần **hiểu nguyên nhân, trade-off, nguyên lý**.

**Lưu ý bằng chứng:** Đây là **framework thực hành** với tài liệu chính thức, không phải kết quả thí nghiệm cho thấy nó luôn hơn các cấu trúc khác. **[P1]**

### Recipe 4 — C4 + Focused Flow Diagrams (ưu tiên khi sơ đồ rối)

**Kích hoạt:** Sơ đồ trộn lẫn quá nhiều cấp trừu tượng hoặc không trả lời được câu hỏi rõ ràng.

1. **System Context:** tác nhân và hệ thống bên ngoài.
2. **Container:** ứng dụng, service và data store chính; ưu tiên cấp này cho phần lớn nhóm phát triển.
3. **Component:** chỉ đi sâu vào một container khi cần.
4. **Code:** chỉ khi giải thích chi tiết implement thực sự có giá trị.
5. Với một kịch bản có thứ tự (checkout, login, failure/retry), tạo **sequence/flow diagram riêng**; không biến Container thành sơ đồ của mọi request.
6. Mỗi sơ đồ phải có **title, scope, audience, legend nếu cần, link đến flow liên quan**. Nhãn phải gần các phần tử tương ứng.

**Lưu ý bằng chứng:** C4 là phương pháp công nghiệp **[P2]**; nghiên cứu về sơ đồ process cho thấy chia module **không mặc nhiên** vượt trội về hiểu/hiệu suất **[E6]**. Nguyên tắc gắn nhãn gần hình có hỗ trợ thực nghiệm **[E5]**.

### Recipe 5 — ADR (ưu tiên khi cần nhớ lý do một lựa chọn)

**Kích hoạt:** Thảo luận cứ lặp lại: `Tại sao dùng Redis?`, `Sao không chọn message queue?`.

1. Tạo `decisions/NNNN-ten-quyet-dinh.md` cho quyết định kiến trúc đáng kể.
2. Có `Status`, `Context`, `Decision`, `Alternatives` (nếu có), `Consequences` cả tích cực và tiêu cực.
3. Dẫn link từ trang kiến trúc hoặc flow liên quan.
4. Quyết định mới thay đổi quyết định cũ → tạo ADR mới, đánh dấu ADR cũ `Superseded` thay vì xóa lịch sử.

**Lưu ý bằng chứng:** ADR là quy ước quản trị tri thức đã được mô tả và sử dụng rộng rãi, **không có căn cứ để khẳng định tự động tăng tốc đọc X%**. **[P3]**

### Recipe 6 — Signaling + Integrated Labels (ưu tiên khi hình khó hiểu)

**Kích hoạt:** Người đọc phải liên tục đối chiếu sơ đồ với bảng chú giải hoặc không biết đường nào là luồng chính.

1. Đặt tên hành động trên mũi tên (ví dụ `POST /payments`, `publish OrderPaid`).
2. Đặt giải thích sát nơi phát sinh; dùng màu/đường nét kết hợp nhãn, **không phụ thuộc riêng vào màu sắc**.
3. Làm nổi đường đi đang được mô tả; đường phụ vẫn có thể truy cập khi cần.
4. Loại bỏ nhãn lặp hoặc hình minh họa không giúp giải thích.

**Lưu ý bằng chứng:** Nghiên cứu minh họa kỹ thuật và meta-analysis về tín hiệu chỉ ra lợi ích cho quá trình học; không nên mặc định mức hiệu quả tương đương cho mọi sơ đồ kiến trúc doanh nghiệp. **[E5], [E7], [E1]**

## 5. CẤU TRÚC KHUYẾN NGHỊ VÀ MẪU CÓ THỂ SAO CHÉP

### 5.1. Cấu trúc thư mục mẫu (điều chỉnh theo quy mô dự án)

```text
docs/
├── index.md                  # Điểm bắt đầu, đọc theo câu hỏi
├── architecture/
│   ├── context.md            # Context + link sơ đồ
│   └── containers.md         # Container + trách nhiệm và liên hệ
├── flows/
│   ├── checkout.md           # Luồng nghiệp vụ chính + lỗi quan trọng
│   └── refund.md
├── tutorials/
│   └── first-run.md
├── how-to/
│   └── run-locally.md
├── reference/
│   ├── api.md
│   └── configuration.md
├── explanations/
│   └── consistency.md
└── decisions/
    └── 0001-database-choice.md
```

**Không bắt buộc tạo mọi thư mục.** Nếu dự án nhỏ, `README.md`, một sơ đồ, một how-to và vài ADR có thể là đủ.

### 5.2. Mẫu `docs/index.md`

```md
# [Tên hệ thống]

> [1–2 câu: hệ thống làm gì, cho ai.]

## Bắt đầu ở đây
- Tôi mới vào dự án → [Chạy thử lần đầu](tutorials/first-run.md)
- Tôi muốn hiểu kiến trúc → [Tổng quan hệ thống](architecture/context.md)
- Tôi cần thay đổi luồng thanh toán → [Luồng checkout](flows/checkout.md)
- Tôi cần cấu hình/API → [Tham chiếu](reference/api.md)
- Tôi cần biết vì sao chọn giải pháp này → [Các quyết định](decisions/)

## 3 điều quan trọng nhất
- [Ràng buộc hoặc invariant quan trọng, có nguồn]
- [Boundary hoặc ownership quan trọng, có nguồn]
- [Link đến điểm cần đọc tiếp]

## Trạng thái tài liệu
- Owner: [nhóm/người phụ trách hoặc Chưa xác minh]
- Cập nhật: [ngày thực tế hoặc Chưa xác minh]
```

### 5.3. Mẫu tài liệu một luồng `flows/<name>.md`

```md
# [Tình huống/nghiệp vụ]

> **Kết luận:** [2–3 câu mô tả kết quả và giới hạn của luồng.]

## Khi nào cần đọc?
[Ví dụ: thêm phương thức thanh toán hoặc sửa retry.]

## Tiền điều kiện và bất biến
- [Điều kiện bắt buộc]
- [Invariant không được vi phạm]

## Luồng chính
1. [Service A] nhận [đầu vào].
2. [Service B] thực hiện [hành động].
3. [Kết quả xác minh được].

## Sơ đồ
[Mermaid/PlantUML/source diagram — chỉ các bước liên quan]

## Lỗi, retry và edge cases
- [Điều kiện] → [Hành vi] → [Cách kiểm tra]

## Tham chiếu
- [API contract](../reference/api.md)
- [ADR liên quan](../decisions/0001-database-choice.md)
```

### 5.4. Mẫu ADR `decisions/NNNN-<name>.md`

```md
# ADR-NNNN: [Quyết định]

- **Status:** Proposed | Accepted | Superseded | Deprecated
- **Date:** [ngày quyết định hoặc Chưa xác minh]

## Context
[Tình huống, ràng buộc, vấn đề cần giải.]

## Decision
[Quyết định cụ thể, không phải ý tưởng mơ hồ.]

## Alternatives
- [Phương án A]: [ưu/nhược nếu đã được đánh giá]

## Consequences
- **Tích cực:** [...]
- **Tiêu cực/rủi ro:** [...]

## Links
[Issue, benchmark, RFC, pull request, tài liệu liên quan]
```

## 6. CHECKLIST CHẤT LƯỢNG — AI TỰ KIỂM TRƯỚC KHI KẾT THÚC

> Nếu câu trả lời nào là “Không” thì sửa hoặc ghi rõ lý do chưa thể sửa. Không tự báo “đạt” khi chưa kiểm chứng.

- [ ] Điểm bắt đầu rõ ràng; người mới biết phải đọc gì tiếp.
- [ ] Mỗi trang trả lời được một nhu cầu/câu hỏi chính.
- [ ] Thông tin quan trọng xuất hiện trước; chi tiết không bắt buộc ở phía sau.
- [ ] Người đọc có thể hoàn thành luồng tác vụ mà không nhảy file vô ích.
- [ ] Sơ đồ đúng cấp trừu tượng, đủ nhãn, có nguồn chỉnh sửa.
- [ ] Không thất lạc API contract, bất biến, edge cases, xử lý lỗi và cảnh báo.
- [ ] Các quyết định lớn có thể truy lại lý do và trạng thái.
- [ ] Liên kết nội bộ, lệnh ví dụ và sơ đồ đã được kiểm tra nếu có công cụ.
- [ ] Không gán số liệu hiệu quả hoặc khẳng định “đã chứng minh” khi không có nghiên cứu đúng phạm vi.
- [ ] Người dùng được biết những giả định và nội dung chưa xác minh.

## 7. NGUỒN NGHIÊN CỨU VÀ MỨC ĐỘ BẰNG CHỨNG

> **Cách đọc:** Nghiên cứu trong môi trường học tập hoặc BPMN cho biết một **nguyên tắc hữu ích**, nhưng không chứng minh mọi dự án phần mềm sẽ đạt cùng hiệu ứng. Framework công nghiệp là kinh nghiệm thực hành, **khác** với thử nghiệm đối chứng.

| Mã | Nguồn | Điều có thể suy ra | Giới hạn |
|---|---|---|---|
| **E1** | Mayer, R. E. (2017), *Using multimedia for e-learning*. [DOI](https://doi.org/10.1111/jcal.12197) | Tổng quan 12 nguyên tắc; segmenting `d=0.70`, coherence `d=0.70`, signaling `d=0.46`, spatial contiguity `d=0.79` trong các nghiên cứu học tập đa phương tiện. | **Không** phải số liệu tăng tốc đọc docs phần mềm. |
| **E2** | *Usage-based chunking of Software Architecture information to assist information finding* (2016), *Journal of Systems and Software*. [DOI](https://doi.org/10.1016/j.jss.2016.09.009) | Có cơ sở nghiên cứu trực tiếp cho gom cụm thông tin kiến trúc dựa theo nhu cầu/nhiệm vụ tìm kiếm. | Không có kết luận “file càng ngắn càng tốt”. |
| **E3** | *The effect of outlines and headings on readers’ recall of text* (1989), *Contemporary Educational Psychology*. [DOI](https://doi.org/10.1016/0361-476X(89)90029-5) | 3 thí nghiệm: dàn ý và heading hỗ trợ ghi nhớ, phối hợp có kết quả ghi nhớ cao trong các điều kiện được thử. | Nghiên cứu trên văn bản đọc, không phải hệ thống tài liệu kỹ thuật nhiều repo. |
| **E4** | *Non-Linear Software Documentation with Interactive Code Examples* (2025), *ACM TOSEM*. [DOI](https://doi.org/10.1145/3702976) | Nghiên cứu thực địa 326 người, 126 tài liệu: chú giải được mở khi cần; người dùng có tương tác và chấp nhận định dạng. | Chủ yếu quan sát hành vi sử dụng, không chứng minh tăng mức hiểu cho mọi tài liệu. |
| **E5** | Purnell, Solman & Sweller (1991), *The effects of technical illustrations on cognitive load*. [DOI](https://doi.org/10.1007/BF00116358) | 4 thí nghiệm ủng hộ đặt mô tả tích hợp ngay trong hình thay vì buộc người đọc dò bảng chú giải tách rời. | Thí nghiệm trong học tập với hình minh họa kỹ thuật, không khảo sát trực tiếp C4. |
| **E6** | Baß et al. (2024), *Exploring Comprehension Strategies of Modular Process Models*. [DOI](https://doi.org/10.3390/brainsci14040303) | Eye-tracking + think-aloud với 25 người; **không có lợi thế tổng thể có ý nghĩa thống kê** cho một kiểu modular hóa qua tất cả process models được thử. | BPMN/process models không tương đương mọi architecture diagram; mẫu nhỏ. |
| **E7** | Schneider et al. (2018), *A meta-analysis of how signaling affects learning with media*. [ScienceDirect](https://www.sciencedirect.com/science/article/pii/S1747938X17300581) | Meta-analysis 103 nghiên cứu, 12.201 người: tín hiệu làm nổi bật thông tin có lợi cho kết quả học tập và tải nhận thức. | Không đồng nghĩa một màu sắc/badge cụ thể sẽ có lợi trong mọi tài liệu. |
| **P1** | [Diátaxis — Official](https://diataxis.fr/) | Bốn nhóm: tutorial, how-to, reference, explanation; cách phân loại theo nhu cầu người đọc. | Framework thực hành; không nêu là bằng chứng thực nghiệm trực tiếp. |
| **P2** | [C4 Model — Official](https://c4model.com/diagrams) | Các cấp Context, Container, Component, Code; website chính thức nêu phần lớn nhóm chỉ cần Context và Container. | Phương pháp trực quan hóa, không phải thử nghiệm nhân quả về khả năng đọc. |
| **P3** | [ADR — Michael Nygard template](https://adr.github.io/adr-templates/) | Cấu trúc Title, Status, Context, Decision, Consequences để lưu quyết định. | Chuẩn thực hành, không phải chứng minh định lượng tác động lên tốc độ đọc. |

## 8. LỆNH MẪU ĐỂ GIAO CHO AI

> **Bạn là trợ lý tài liệu kỹ thuật. Hãy đọc `ai/skills/docs-author/references/AI_DOCUMENTATION_PLAYBOOK.md` rồi rà soát tài liệu dự án. Đầu tiên xác định các nhu cầu người đọc và chọn tối đa 3 phương pháp phù hợp từ bảng mục 1. Tạo hoặc sửa `docs/index.md` thành bản đồ điều hướng theo câu hỏi. Chia/gộp nội dung theo luồng hoặc nhiệm vụ, giữ nguyên tất cả API contract, constraints, edge cases, các quyết định và bằng chứng. Nếu có sơ đồ phức tạp, chọn đúng cấp C4 và tạo flow riêng khi cần. Sửa liên kết; so sánh nội dung trước/sau; báo cáo file đã đổi, lý do, và phần chưa thể xác minh. Không thêm chi tiết kiến trúc chưa có căn cứ.**

---

**Tóm tắt một câu cho AI:** *Hãy tổ chức tài liệu theo câu hỏi của người đọc, trình bày kết luận trước và chi tiết sau, vẽ đúng cấp độ, giữ một nguồn sự thật cho mỗi thông tin kỹ thuật, kiểm tra không mất dữ liệu.*
