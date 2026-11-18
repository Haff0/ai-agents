using Hrm.Domain.Common;

namespace Hrm.Domain.Tenancy;

public sealed class Project : AggregateRoot<Guid>, ITenantScoped
{
    public const int MaxNameLength = 200;
    public const string FallbackBranch = "main";

    public Guid TenantId { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public string? RepoUrl { get; private set; }
    public string DefaultBranch { get; private set; } = FallbackBranch;

    /// <summary>Cấu hình JSON có phiên bản (schema ở Hrm.Application: ProjectSettings). Null = kế thừa toàn bộ mặc định hệ thống.</summary>
    public string? SettingsJson { get; private set; }

    /// <summary>Project mặc định của tenant: nơi nhận request không chỉ định projectId (giai đoạn chuyển tiếp).</summary>
    public bool IsDefault { get; private set; }

    public DateTime CreatedUtc { get; private set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; private set; } = DateTime.UtcNow;

    private Project() { }

    public static Project Create(
        Guid id,
        Guid tenantId,
        string name,
        string? repoUrl = null,
        string? defaultBranch = null,
        string? settingsJson = null,
        bool isDefault = false
    )
    {
        if (id == Guid.Empty)
            throw new ArgumentException("Project id must not be empty.", nameof(id));
        if (tenantId == Guid.Empty)
            throw new ArgumentException("Tenant id must not be empty.", nameof(tenantId));
        var now = DateTime.UtcNow;
        return new Project
        {
            Id = id,
            TenantId = tenantId,
            Name = Tenant.NormalizeName(name),
            RepoUrl = NormalizeOptional(repoUrl),
            DefaultBranch = NormalizeBranch(defaultBranch),
            SettingsJson = NormalizeOptional(settingsJson),
            IsDefault = isDefault,
            CreatedUtc = now,
            UpdatedUtc = now,
        };
    }

    public void Update(string name, string? repoUrl, string? defaultBranch)
    {
        Name = Tenant.NormalizeName(name);
        RepoUrl = NormalizeOptional(repoUrl);
        DefaultBranch = NormalizeBranch(defaultBranch);
        UpdatedUtc = DateTime.UtcNow;
    }

    public void ReplaceSettings(string? settingsJson)
    {
        SettingsJson = NormalizeOptional(settingsJson);
        UpdatedUtc = DateTime.UtcNow;
    }

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string NormalizeBranch(string? branch) =>
        string.IsNullOrWhiteSpace(branch) ? FallbackBranch : branch.Trim();
}
