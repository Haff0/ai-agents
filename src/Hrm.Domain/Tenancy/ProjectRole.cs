namespace Hrm.Domain.Tenancy;

/// <summary>Vai trò trong một project. Thứ tự giá trị = mức quyền tăng dần.</summary>
public enum ProjectRole
{
    Viewer = 0,
    Maintainer = 1,
    Owner = 2,
}

/// <summary>Hành động ở mức project mà API kiểm tra theo vai trò.</summary>
public enum ProjectPermission
{
    /// <summary>Xem project, work request, kết quả, tìm kiếm mã.</summary>
    Read,

    /// <summary>Tạo, huỷ, thử lại work request (kích hoạt run).</summary>
    Run,

    /// <summary>Đổi tên/repo/nhánh/cấu hình project.</summary>
    Configure,

    /// <summary>Thêm, đổi vai trò, gỡ thành viên.</summary>
    ManageMembers,
}

public static class ProjectRoleExtensions
{
    /// <summary>Ma trận vai trò × hành động: viewer chỉ đọc, maintainer chạy được, owner đổi cấu hình và thành viên.</summary>
    public static bool Allows(this ProjectRole role, ProjectPermission permission) =>
        permission switch
        {
            ProjectPermission.Read => true,
            ProjectPermission.Run => role >= ProjectRole.Maintainer,
            ProjectPermission.Configure => role >= ProjectRole.Owner,
            ProjectPermission.ManageMembers => role >= ProjectRole.Owner,
            _ => false,
        };
}
