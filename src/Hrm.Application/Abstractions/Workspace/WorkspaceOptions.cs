namespace Hrm.Application.Abstractions.Workspace;

public sealed class WorkspaceOptions
{
    public const string SectionName = "Workspace";

    public string RootPath { get; set; } =
        System.IO.Path.Combine(System.IO.Path.GetTempPath(), "hrm-workspaces");

    public string GitExecutable { get; set; } = "git";

    /// <summary>Allowed URL schemes for remote repos ("file" is governed by <see cref="AllowFileRepos"/>).</summary>
    public string[] AllowedRepoSchemes { get; set; } = new[] { "https", "ssh" };

    /// <summary>Permit local file repos. For tests only.</summary>
    public bool AllowFileRepos { get; set; }

    public CloneOptions Clone { get; set; } = new();
    public List<RepoProfile> RepoProfiles { get; set; } = new();
    public int OrphanGraceMinutes { get; set; } = 60;
    public long MaxReposBytes { get; set; } = 20L * 1024 * 1024 * 1024;
    public long MaxRunsBytes { get; set; } = 10L * 1024 * 1024 * 1024;
    public int GcIntervalHours { get; set; } = 24;

    public void Validate()
    {
        if (
            !Enum.IsDefined(Clone.Strategy)
            || Clone.Depth < 1
            || OrphanGraceMinutes < 0
            || MaxReposBytes < 1
            || MaxRunsBytes < 1
            || GcIntervalHours < 1
        )
            throw new WorkspaceException("Invalid workspace clone, grace, quota or GC settings.");
        if (
            RepoProfiles.Select(p => p.RepoUrl).Distinct(StringComparer.Ordinal).Count()
            != RepoProfiles.Count
        )
            throw new WorkspaceException("Repository profiles must have unique repository URLs.");
        foreach (var profile in RepoProfiles)
            if (
                string.IsNullOrWhiteSpace(profile.RepoUrl)
                || profile.CloneStrategy is { } strategy && !Enum.IsDefined(strategy)
                || profile.Depth is < 1
                || profile.Submodules is not ("none" or "recursive")
                || profile.Lfs is not ("reject" or "fetch")
            )
                throw new WorkspaceException("Invalid workspace repository profile.");
    }

    public int GitTimeoutSeconds { get; set; } = 600;

    /// <summary>
    /// Thư mục run (<c>runs/&lt;id&gt;</c>) không hoạt động quá số giờ này sẽ bị dọn khi WorkRequest không còn chạy.
    /// 0 hoặc âm = tắt dọn dẹp.
    /// </summary>
    public int RetentionHours { get; set; } = 24;

    /// <summary>Chu kỳ quét dọn (phút); tối thiểu 1.</summary>
    public int CleanupIntervalMinutes { get; set; } = 60;
}

public enum CloneStrategy
{
    Full,
    Partial,
    Shallow,
}

public sealed class CloneOptions
{
    public CloneStrategy Strategy { get; set; } = CloneStrategy.Partial;
    public int Depth { get; set; } = 50;
}

public sealed class RepoProfile
{
    public string RepoUrl { get; set; } = "";
    public CloneStrategy? CloneStrategy { get; set; }
    public int? Depth { get; set; }
    public string Submodules { get; set; } = "none";
    public string Lfs { get; set; } = "reject";
}
