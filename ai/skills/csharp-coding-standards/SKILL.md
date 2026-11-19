---
name: csharp-coding-standards
description: C# Coding Standards and Best Practices for this project.
---

# C# Coding Standards & Best Practices

Bộ quy tắc này đảm bảo mã nguồn C# luôn sạch, nhất quán và dễ bảo trì. Tất cả các thay đổi mã nguồn phải tuân thủ nghiêm ngặt các quy tắc dưới đây.

## 1. Naming Conventions (Quy tắc đặt tên)

- **PascalCase**: Dùng cho Class, Method, Property, Interface, Struct, Enum.
  - Interface phải bắt đầu bằng chữ `I` (ví dụ: `ITicketingService`).
- **camelCase**: Dùng cho biến cục bộ (local variables), tham số phương thức (method parameters).
- **_camelCase** (Private Fields): Tất cả các private field trong class phải bắt đầu bằng dấu gạch dưới (ví dụ: `_dbContext`, `_encryptionService`).
- **Constants**: PascalCase (phổ biến trong .NET) hoặc ALL_CAPS.

## 2. Code Formatting (Định dạng mã)

- **Braces**: Sử dụng Allman style (Dấu ngoặc nhọn mở nằm trên một dòng mới).

    ```csharp
    public void MyMethod()
    {
        if (condition)
        {
            // Do something
        }
    }
    ```

- **Indentation**: Sử dụng 4 khoảng trắng (Spaces), không dùng Tab.
- **Spaces**:
  - Dấu cách sau dấu phẩy (`,`).
  - Dấu cách trước và sau các toán tử (`+`, `-`, `==`, `&&`, v.v.).
  - Không có dấu cách giữa tên phương thức và dấu ngoặc đơn mở.

## 3. Best Practices (Quy tắc lập trình tốt)

- **Async/Await**: Sử dụng lập trình bất đồng bộ cho tất cả các hoạt động I/O (Database, API calls). Luôn sử dụng hậu tố `Async` cho tên phương thức bất đồng bộ.
- **Var**: Sử dụng `var` khi kiểu dữ liệu đã rõ ràng ở phía bên phải (ví dụ: `var list = new List<string>();`). Tránh dùng `var` khi kiểu dữ liệu không hiển nhiên.
- **Null Safety**:
  - Sử dụng `?` cho nullable types.
  - Sử dụng pattern matching để kiểm tra null: `if (variable is null)`.
- **LINQ**: Ưu tiên sử dụng Method Syntax cho các truy vấn đơn giản và Query Syntax nếu truy vấn quá phức tạp.
- **Dependency Injection**: Luôn tiêm phụ thuộc qua Constructor. Tránh sử dụng Service Locator pattern.

## 4. Business Logic Specifics (Quy tắc nghiệp vụ cụ thể)

- **Seat Calculation**: Khi tính toán số lượng chỗ ngồi hoặc vé, luôn nhân `PassengerType.Number` với `Quantity`.
  - Công thức: `TotalSeats = Quantity * (PassengerType.Number ?? 1)`
- **Price Calculation**: Luôn xử lý giá theo kiểu `decimal` để tránh lỗi làm tròn.
- **Error Handling**: Sử dụng `ErrorModel` hoặc các lớp kết quả chuẩn của dự án để trả về thông báo lỗi thay vì ném exception cho các lỗi nghiệp vụ thông thường.

## 5. Commenting (Chú thích)

- Viết comment bằng tiếng Việt ngắn gọn, súc tích.
- Giải thích "Tại sao" (Why) hơn là "Cái gì" (What) nếu mã nguồn không tự giải thích được.
- Sử dụng XML documentation (`///`) cho các phương thức Public API.

## 6. Quy trình làm việc & Build (Tối ưu tốc độ)

- **Không build quá nhiều lần**: Để hỗ trợ làm việc nhanh hơn, tuyệt đối không chạy lệnh `dotnet build` liên tục sau mỗi lần sửa code nhỏ thay vào đó sử dụng IDE feedback hoặc tự đọc source code.
- **Tự kiểm tra code (Local/Mental Check)**: Mỗi lần code xong một đoạn code mới, hãy tự đọc và kiểm tra (review) kỹ lại nguyên function đó để xem có nguy cơ bị lỗi build nào không (ví dụ: sai kiểu dữ liệu, thiếu using, chấm phẩy, v.v.).
- **Build 1 lần cuối cùng**: Khi đã code xong TẤT CẢ các sửa đổi của một task, mới chạy lệnh build 1 lần duy nhất để xác nhận.

---
*Lưu ý: Luôn tự kiểm tra mã nguồn bằng mắt hoặc IDE lints thay vì phụ thuộc vào build liên tục.*
