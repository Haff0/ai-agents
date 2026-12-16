# Quy tắc: project test .NET (Membership, Ticketing, Stock)

Đọc khi viết, sửa hoặc review test. Khi nào được chạy test: `ai/rules/build-test.md`. Áp dụng cho project test **mới**; project cũ chỉ chuyển khi người dùng yêu cầu.

Mục tiêu: sửa test chỉ ảnh hưởng một nhóm nhỏ, và chạy lại được đúng nhóm đó.

## 1. Chia project: theo tính năng, không theo ticket, không gom một cục

```text
tests/membership/
  Membership.Tests.props              # cấu hình chung, project tự <Import>
  Membership.TestKit/                 # chỉ builder mà >= 2 project dùng
  Membership.Member.Tests/            # một project = một tính năng
    Membership.Member.Tests.csproj
    MembershipMemberController/       # thư mục = class được test
      UpdateCustomerTests.cs          # file = một method
  Membership.Payment.Tests/
  Membership.Payment.ManualTests/     # chạm DB hoặc dịch vụ thật
```

- Ticket mới thêm test vào project của tính năng; chưa có thì tạo project đó.
- Project test chỉ tham chiếu project production nó cần và `TestKit`; không tham chiếu project test khác.
- `TestKit` đổi là mọi project build lại: giữ thật nhỏ. Helper dùng trong một project thì để trong project đó.
- Không dùng `Directory.Build.props` ở `tests/<repo>/`: nó ăn cả vào project cũ.

## 2. Format

`tests/membership/Membership.Tests.props`:

```xml
<Project>
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <LangVersion>latest</LangVersion>
    <Nullable>disable</Nullable>
    <IsPackable>false</IsPackable>
    <IsTestProject>true</IsTestProject>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1" />
    <PackageReference Include="xunit" Version="2.9.3" />
    <PackageReference Include="xunit.runner.visualstudio" Version="3.1.5" />
    <PackageReference Include="Moq" Version="4.20.72" />
  </ItemGroup>
  <!-- Không có giá trị mặc định: đường dẫn worktree của từng task sẽ bị xóa sau task. -->
  <Target Name="RequireBoApiRoot" BeforeTargets="ResolveProjectReferences">
    <Error Condition="'$(MembershipBoApiRoot)' == ''" Text="Đặt MembershipBoApiRoot (biến môi trường hoặc -p:) trỏ tới thư mục BoApi của worktree đang test." />
  </Target>
</Project>
```

`Membership.Member.Tests.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <Import Project="..\Membership.Tests.props" />
  <ItemGroup>
    <ProjectReference Include="$(MembershipBoApiRoot)\BoApi\BoApi.csproj" />
  </ItemGroup>
</Project>
```

- Framework khác (nhánh hotfix): ghi đè `TargetFramework` trong csproj, sau dòng `Import`.
- Ticketing và Stock dùng cùng cấu trúc, đổi tiền tố.

## 3. Viết test

- Tên method: `<Method>_<Điều kiện>_<Kết quả>`. Mỗi test một hành vi, bố cục Arrange/Act/Assert.
- Mỗi class có `[Trait("Ticket", "<KEY>")]` để chạy theo ticket.
- Dữ liệu vào đúng hình dạng production: claim lấy từ token do `JWTHelper` sinh rồi đọc qua đúng cấu hình JWT của app, không tự dựng.
- Giả dependency bằng Moq; không viết class implement cả interface.
- Không gọi mạng hay DB thật trong `*.Tests` (để ở `*.ManualTests`). EF InMemory: tên DB mới cho mỗi test.
- Không phụ thuộc thứ tự chạy, `DateTime.Now` hay dữ liệu của test khác.
- Test phải fail khi bỏ phần sửa của code. Không assert lại đúng giá trị do chính fake tạo ra.

## 4. Chạy đúng nhóm

```powershell
$env:MembershipBoApiRoot = '<worktree>\BoApi'
dotnet test tests/membership/Membership.Member.Tests                                   # một tính năng
dotnet test tests/membership/Membership.Member.Tests --filter "FullyQualifiedName~UpdateCustomerTests"  # một file
dotnet test tests/membership/Membership.Member.Tests --filter "Ticket=YC-974"          # một ticket
```
