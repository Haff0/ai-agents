# pytest

## K-pytest-001 · Lỗi ở teardown của fixture được báo là ERROR
- Điều cần biết: Assert hoặc exception ném ra ở phần teardown (sau `yield`) của fixture được báo là ERROR, không phải FAILED. Muốn test FAILED thì gọi hàm kiểm tra trong thân test.
- Khi nào dùng: Fixture tự kiểm tra lỗi (5xx, JS error) sau `yield`, test hiện ERROR thay vì FAILED.
- Bằng chứng: https://docs.pytest.org/en/stable/how-to/fixtures.html
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-25
