# Căn cứ cho bản tổng quan khách hàng

Các nguồn dưới đây đã được đối chiếu khi thiết kế mẫu ngày 2026-10-28. Chúng nghiên cứu việc truyền đạt nội dung nghiên cứu, không trực tiếp thử nghiệm workflow review plan phần mềm của repo này.

| Nguồn | Kết quả liên quan | Áp dụng đề xuất và giới hạn |
|---|---|---|
| Santesso và cộng sự (2015), *A summary to communicate evidence from systematic reviews to the public improved understanding and accessibility of information: a randomized controlled trial*. [Bản tóm tắt nghiên cứu tại University at Buffalo](https://researchconnect.buffalo.edu/en/publications/a-summary-to-communicate-evidence-from-systematic-reviews-to-the-/), [PubMed](https://pubmed.ncbi.nlm.nih.gov/25034199/). | Thử nghiệm ngẫu nhiên trên 143 người thuộc 5 quốc gia; với mẫu mới, tỷ lệ hiểu lợi ích, tác hại và chất lượng bằng chứng là 53% so với 18% ở mẫu cũ. | Hỗ trợ trình bày lợi ích, giới hạn và bằng chứng bằng ngôn ngữ phổ thông. Thử nghiệm đánh giá cả mẫu; không tách được tác dụng riêng của độ ngắn hay từng trường. |
| Lorch & Lorch (1996), *Effects of headings on text recall and summarization*. [University of Kentucky](https://scholars.uky.edu/en/publications/effects-of-headings-on-text-recall-and-summarization/), DOI: [10.1006/ceps.1996.0022](https://doi.org/10.1006/ceps.1996.0022). | Hai thí nghiệm ghi nhận tiêu đề hỗ trợ nhớ chủ đề chưa quen; tác dụng tương tác với mức quen thuộc và lượng nội dung dành cho chủ đề. | Hỗ trợ dùng tiêu đề rõ nghĩa để định hướng người đọc. Không chứng minh mọi tiêu đề hay bộ bảy câu hỏi đều tăng tốc review. |
| August và cộng sự (2022), *Paper Plain: Making Medical Research Papers Approachable to Healthcare Consumers with Natural Language Processing*. [Bài nghiên cứu](https://arxiv.org/abs/2203.00130). | Người tham gia dùng giao diện kết hợp câu hỏi dẫn đường, định nghĩa và tóm tắt dễ hiểu thấy việc đọc dễ hơn, không giảm kết quả hiểu bài so với trình đọc PDF thông thường. | Gợi ý đưa câu trả lời ngắn trước và liên kết về nguồn chi tiết. Đánh giá cả nhóm tính năng trong bối cảnh bài nghiên cứu y khoa; không chứng minh riêng hiệu quả của file Markdown hay liên kết. |

## Những lựa chọn cần đánh giá trong repo

- Bảy câu hỏi cố định, khoảng 150–250 từ và bảng so sánh nhiều plan là thiết kế ban đầu theo nhu cầu của người dùng, không phải chuẩn khoa học đã được xác nhận.
- Một file đi kèm mỗi plan và cập nhật cùng lần bàn giao là yêu cầu workflow của người dùng. Tác dụng chống lỗi thời chưa được đo trong repo.
- Không khẳng định tiết kiệm một tỷ lệ thời gian, tăng chất lượng AI hay tăng độ chính xác chỉ nhờ có bản tổng quan.
- Nếu được yêu cầu đánh giá hiệu quả, dùng các nhóm plan tương đương, đổi thứ tự đọc để giảm ảnh hưởng quen nội dung; ghi thời gian review, câu trả lời đúng về khả năng/giới hạn và số lần mở tài liệu chi tiết. Báo quy mô mẫu và giới hạn; không biến đánh giá nội bộ nhỏ thành bằng chứng phổ quát.
- Phương pháp không bảo đảm bản tóm tắt trung thực. Mọi khả năng, điều kiện và khẳng định sẵn sàng vẫn phải truy được về plan hoặc bằng chứng cụ thể.
