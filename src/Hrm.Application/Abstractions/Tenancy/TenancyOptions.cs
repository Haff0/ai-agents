using Hrm.Application.Abstractions.Routing;

namespace Hrm.Application.Abstractions.Tenancy;

/// <summary>Cấu hình hệ thống cho đa tenant (section "Tenancy"). Giới hạn ở đây là TRẦN: project chỉ được siết chặt hơn.</summary>
public sealed class TenancyOptions
{
    public const string SectionName = "Tenancy";

    /// <summary>
    /// Giai đoạn chuyển tiếp: chủ thể chưa là thành viên của project mặc định vẫn có quyền ngầm trên đó
    /// (work:write → maintainer, work:read → viewer) để client cũ không bị gãy. Tắt khi mọi client đã dùng project/thành viên tường minh.
    /// </summary>
    public bool ImplicitDefaultProjectAccess { get; set; } = true;

    /// <summary>true = bắt buộc projectId (route hoặc header X-Project-Id), thiếu → 400. Mặc định false trong giai đoạn chuyển tiếp.</summary>
    public bool RequireProjectId { get; set; }

    public SystemLimitsOptions Limits { get; set; } = new();

    public RowLevelSecurityOptions RowLevelSecurity { get; set; } = new();
}

/// <summary>Trần toàn hệ thống. Null = không giới hạn ở cấp hệ thống.</summary>
public sealed class SystemLimitsOptions
{
    /// <summary>CLI được phép dùng (null = mọi CLI đã cấu hình). Project chỉ được chọn tập con.</summary>
    public List<string>? AllowedClis { get; set; }

    /// <summary>Model được phép dùng (null = mọi model). Project chỉ được chọn tập con.</summary>
    public List<string>? AllowedModels { get; set; }

    /// <summary>Tier cao nhất cho phép. Project chỉ được hạ thấp hơn.</summary>
    public ModelTier MaxTier { get; set; } = ModelTier.T4;

    public int? MaxConcurrentRunsPerProject { get; set; }
    public int? MaxConcurrentRunsPerTenant { get; set; }
    public int? MaxRequestsPerDayPerProject { get; set; }
    public int? MaxQueuedPerProject { get; set; }
    public int? MaxQueuedPerTenant { get; set; }
    public decimal? MaxMonthlyBudgetUsd { get; set; }

    /// <summary>false = CLI trong sandbox không được có mạng; project không thể bật lại.</summary>
    public bool AllowNetwork { get; set; } = true;

    /// <summary>Run ở trạng thái Running quá lâu không cập nhật (worker chết) thôi được tính vào giới hạn đồng thời.</summary>
    public int StaleRunMinutes { get; set; } = 180;
}

public sealed class RowLevelSecurityOptions
{
    /// <summary>true = mỗi kết nối Postgres đặt <c>app.tenant_id</c>/<c>app.bypass_rls</c> theo ITenantContext (xem documentation/architecture/multi-tenancy.md).</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// true = lúc khởi động tự áp (Enabled) hoặc gỡ (không Enabled) policy RLS bằng script idempotent.
    /// Mặc định false: production áp policy qua migration/ops, không phải lúc app khởi động.
    /// </summary>
    public bool ApplyOnStartup { get; set; }
}
