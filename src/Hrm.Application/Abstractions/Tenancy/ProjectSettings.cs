using System.Text.Json;
using System.Text.Json.Serialization;
using Hrm.Application.Abstractions.Guardrails;
using Hrm.Application.Abstractions.Routing;

namespace Hrm.Application.Abstractions.Tenancy;

/// <summary>
/// Cấu hình riêng của project (lưu JSON trong <c>Project.SettingsJson</c>, có <see cref="SchemaVersion"/>).
/// Trường null = kế thừa mặc định hệ thống (<see cref="TenancyOptions.Limits"/>). Project chỉ được SIẾT CHẶT hơn trần hệ thống.
/// </summary>
public sealed class ProjectSettings
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public RoutingSettings? Routing { get; set; }
    public QuotaSettings? Quota { get; set; }
    public SandboxSettings? Sandbox { get; set; }
    public GitSettings? Git { get; set; }
    public ReviewSettings? Review { get; set; }
    public ProjectChangePolicy? Guardrails { get; set; }
}

public sealed class RoutingSettings
{
    /// <summary>CLI được phép chạy (tập con của trần hệ thống).</summary>
    public List<string>? AllowedClis { get; set; }

    /// <summary>Model được phép chạy (tập con của trần hệ thống).</summary>
    public List<string>? AllowedModels { get; set; }

    /// <summary>Tier cao nhất router được chọn cho project này.</summary>
    public ModelTier? MaxTier { get; set; }
}

public sealed class QuotaSettings
{
    public int? MaxConcurrentRuns { get; set; }
    public int? MaxRequestsPerDay { get; set; }
    public int? MaxQueuedRequests { get; set; }

    /// <summary>Ngân sách tháng (USD). Lưu và kiểm tra trần; việc trừ chi phí thực tế thuộc plan 007.</summary>
    public decimal? MonthlyBudgetUsd { get; set; }
}

public sealed class SandboxSettings
{
    /// <summary>false = CLI không có mạng. true chỉ hợp lệ khi trần hệ thống cho phép. (Áp dụng thực tế bởi plan 012.)</summary>
    public bool? AllowNetwork { get; set; }
}

public sealed class GitSettings
{
    /// <summary>Tên Git host (github, gitlab, ...). (Đọc bởi plan 011.)</summary>
    public string? Provider { get; set; }

    public bool? OpenPullRequest { get; set; }
}

public sealed class ReviewSettings
{
    public bool? RequireHumanApproval { get; set; }
    public bool? RequireIndependentReview { get; set; }
}

/// <summary>Giá trị HIỆU LỰC của project sau khi gộp với trần hệ thống. Đây là thứ router/quota/sandbox/Git đọc.</summary>
public sealed record EffectiveProjectSettings(
    IReadOnlyList<string>? AllowedClis,
    IReadOnlyList<string>? AllowedModels,
    ModelTier MaxTier,
    int? MaxConcurrentRuns,
    int? MaxRequestsPerDay,
    int? MaxQueuedRequests,
    decimal? MonthlyBudgetUsd,
    bool AllowNetwork,
    bool RequireHumanApproval,
    bool RequireIndependentReview,
    string? GitProvider,
    bool OpenPullRequest
)
{
    public ProjectChangePolicy? Guardrails { get; init; }

    public ProjectRoutingPolicy ToRoutingPolicy() => new(AllowedClis, AllowedModels, MaxTier);
}

public sealed class ProjectSettingsException : Exception
{
    public ProjectSettingsException(string message, Exception? inner = null)
        : base(message, inner) { }
}

/// <summary>Cấu hình project hỏng (JSON không đọc được hoặc phiên bản không hỗ trợ) khi đang chạy: dừng thay vì chạy lỏng hơn ý định.</summary>
public sealed class ProjectConfigurationException : Exception
{
    public ProjectConfigurationException(string message, Exception? inner = null)
        : base(message, inner) { }
}

public static class ProjectSettingsCodec
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        // Schema chặt: trường lạ (gõ sai tên) bị từ chối thay vì lặng lẽ bỏ qua.
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
    };

    public static ProjectSettings Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new ProjectSettings();

        ProjectSettings? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<ProjectSettings>(json, Options);
        }
        catch (JsonException ex)
        {
            throw new ProjectSettingsException($"Invalid project settings JSON: {ex.Message}", ex);
        }

        if (parsed is null)
            throw new ProjectSettingsException("Project settings must be a JSON object.");
        if (parsed.SchemaVersion < 1 || parsed.SchemaVersion > ProjectSettings.CurrentSchemaVersion)
            throw new ProjectSettingsException(
                $"Unsupported settings schemaVersion {parsed.SchemaVersion} (supported: 1..{ProjectSettings.CurrentSchemaVersion})."
            );
        return parsed;
    }

    public static bool TryParse(string? json, out ProjectSettings settings, out string? error)
    {
        try
        {
            settings = Parse(json);
            error = null;
            return true;
        }
        catch (ProjectSettingsException ex)
        {
            settings = new ProjectSettings();
            error = ex.Message;
            return false;
        }
    }

    public static string Serialize(ProjectSettings settings)
    {
        settings.SchemaVersion = ProjectSettings.CurrentSchemaVersion;
        return JsonSerializer.Serialize(settings, Options);
    }
}
