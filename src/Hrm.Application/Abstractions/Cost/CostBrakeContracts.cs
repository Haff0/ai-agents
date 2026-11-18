using Hrm.Domain.Cost;

namespace Hrm.Application.Abstractions.Cost;

public sealed class CostBrakeOptions
{
    public const string SectionName = "Cost:Brake";

    /// <summary>Tắt mặc định: khi tắt, cổng phanh không đọc DB và không bao giờ chặn.</summary>
    public bool Enabled { get; set; }

    /// <summary><c>DryRun</c> (mặc định) chỉ ghi và kiểm audit, <c>Enforce</c> mới chặn nguồn mới.</summary>
    public string Mode { get; set; } = CostBrakeConfigModes.DryRun;

    /// <summary>Cảnh báo bất thường chỉ được xét trong cửa sổ này tính từ lúc tạo.</summary>
    public int TripWindowMinutes { get; set; } = 120;

    /// <summary>Mức tối thiểu của cảnh báo bất thường để kích hoạt phanh: <c>critical</c> hoặc <c>warning</c>.</summary>
    public string MinSeverity { get; set; } = CostAnomalySeverities.Critical;

    /// <summary>Việc nạp issue bị phanh được hoãn từng đợt này rồi thử lại, không tiêu hao số lần thử.</summary>
    public int IssueIntakeDeferMinutes { get; set; } = 10;

    public string EffectiveMode =>
        Mode == CostBrakeConfigModes.Enforce ? CostBrakeModes.Enforce : CostBrakeModes.DryRun;

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (Mode is not (CostBrakeConfigModes.DryRun or CostBrakeConfigModes.Enforce))
            errors.Add("Cost:Brake:Mode must be DryRun or Enforce.");
        if (TripWindowMinutes is < 1 or > 1440)
            errors.Add("Cost:Brake:TripWindowMinutes must be in 1..1440.");
        if (!CostAnomalySeverities.IsValid(MinSeverity))
            errors.Add("Cost:Brake:MinSeverity must be warning or critical.");
        if (IssueIntakeDeferMinutes is < 1 or > 240)
            errors.Add("Cost:Brake:IssueIntakeDeferMinutes must be in 1..240.");
        return errors;
    }
}

public static class CostBrakeConfigModes
{
    public const string DryRun = "DryRun";
    public const string Enforce = "Enforce";
}

/// <summary>Cổng kiểm của từng nguồn mới. Chỉ trả "có chặn không"; không bao giờ đổi trần hay hủy run.</summary>
public interface ICostBrakeGate
{
    Task<bool> BlocksAsync(Guid tenantId, Guid projectId, string source, CancellationToken ct);
}

/// <summary>Ném khi một nguồn bị phanh; bên gọi hoãn hoặc từ chối việc mới với lý do cố định.</summary>
public sealed class CostBrakeBlockedException(string source)
    : InvalidOperationException("cost_brake:" + source)
{
    public string Source { get; } = source;
}

public sealed record CostBrakeView
{
    public Guid Id { get; init; }
    public Guid ProjectId { get; init; }
    public string Source { get; init; } = "";
    public string Mode { get; init; } = "";
    public string State { get; init; } = "";
    public string Trigger { get; init; } = "";
    public Guid? TriggerAlertId { get; init; }
    public DateTime TrippedUtc { get; init; }
    public DateTime? ReleasedUtc { get; init; }
    public string? ReleasedBy { get; init; }
    public string? ReleaseReason { get; init; }
}

public interface ICostBrakeService
{
    /// <summary>Xét các cảnh báo bất thường gần đây của project; trả số phanh mới. Không làm gì khi tắt.</summary>
    Task<int> EvaluateProjectAsync(Guid tenantId, Guid projectId, CancellationToken ct);

    Task<IReadOnlyList<CostBrakeView>> ListAsync(Guid projectId, CancellationToken ct);

    /// <summary>null khi phanh không thuộc project; ném <see cref="CostBrakeException"/> khi thiếu lý do hoặc đã mở lại.</summary>
    Task<CostBrakeView?> ReleaseAsync(
        Guid projectId,
        Guid brakeId,
        string actor,
        string? reason,
        CancellationToken ct
    );
}
