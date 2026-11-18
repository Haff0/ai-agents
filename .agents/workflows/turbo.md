---
description: Turbo mode - tự động chấp nhận tất cả các lệnh thông dụng trong dự án, không cần hỏi lại
---

// turbo-all

## Mục đích

Workflow này kích hoạt chế độ **turbo-all**, cho phép AI tự động chạy **tất cả các lệnh** liên quan đến dự án mà không cần hỏi lại người dùng.

## Các nhóm lệnh được tự động chấp nhận

### 1. dotnet - Build, Restore, Test

```
dotnet build **
dotnet restore **
dotnet test **
dotnet run **
dotnet publish **
dotnet format **
dotnet list **
dotnet ef **
```

### 2. Git - Đọc thông tin (không push, không xóa)

```
git status
git log **
git diff **
git branch **
git show **
git stash list
git fetch **
git remote -v
```

### 3. PowerShell - Đọc, Tìm kiếm, Lọc

```
Get-ChildItem **
Select-String **
Get-Content **
Where-Object **
Select-Object **
Sort-Object **
Format-Table **
Write-Output **
Out-File **
powershell **
Format-List
Select-String **
head **
findstr **
```

### 4. Kết hợp Pipeline

```
dotnet build ** | Select-String ** | Select-Object **
dotnet build ** 2>&1 | **
git ** | **
Get-ChildItem ** | **
```

## Lệnh KHÔNG được tự động chạy (vẫn cần xác nhận)

- `git push`, `git push --force` — đẩy code lên remote
- `git reset --hard` — xóa thay đổi
- `Remove-Item`, `rm -rf` — xóa file/thư mục
- `dotnet ef database drop` — xóa database
- `DROP TABLE`, `DELETE FROM` — thao tác SQL nguy hiểm
- Bất kỳ lệnh nào có thể gây mất dữ liệu không phục hồi được
