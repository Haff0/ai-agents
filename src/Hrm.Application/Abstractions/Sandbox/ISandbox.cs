namespace Hrm.Application.Abstractions.Sandbox;

/// <summary>Tên chuẩn của các backend (khớp cấu hình <c>Sandbox:Backend</c> / <c>Sandbox:Priority</c>).</summary>
public static class SandboxBackendNames
{
    public const string Auto = "Auto";
    public const string Docker = "Docker";
    public const string Bubblewrap = "Bubblewrap";
    public const string JobObject = "JobObject";
    public const string None = "None";
}

/// <summary>Những gì một backend thực sự cưỡng chế (không phải "cố gắng"). Dùng để ghi log và để test đối kháng biết mong đợi gì.</summary>
[Flags]
public enum SandboxCapabilities
{
    None = 0,

    /// <summary>CLI không đọc/ghi được file ngoài workspace (và các mount chỉ đọc đã khai báo).</summary>
    FilesystemIsolation = 1 << 0,

    /// <summary>Chế độ mạng None được cưỡng chế (không có đường ra mạng).</summary>
    NetworkIsolation = 1 << 1,

    /// <summary>Chế độ Allowlist được cưỡng chế (chặn domain ngoài danh sách, kể cả khi CLI bỏ qua proxy).</summary>
    NetworkAllowlist = 1 << 2,

    /// <summary>CLI không thấy biến môi trường của Worker ngoài những biến được truyền rõ ràng.</summary>
    EnvironmentIsolation = 1 << 3,

    ProcessLimit = 1 << 4,
    MemoryLimit = 1 << 5,
    CpuLimit = 1 << 6,

    /// <summary>Dung lượng ghi bị giới hạn (tmpfs có size và/hoặc watchdog đo workspace).</summary>
    DiskLimit = 1 << 7,

    /// <summary>Toàn bộ cây process bị diệt khi huỷ/timeout/dispose, kể cả khi Worker sập.</summary>
    KillTreeOnDispose = 1 << 8,
}

/// <summary>Thư mục làm việc của CLI. <see cref="GitCommonDir"/> chỉ có khi WorkDir là git worktree.</summary>
/// <param name="WorkDir">Thư mục workspace (ghi được).</param>
/// <param name="GitCommonDir">Thư mục <c>.git</c> của repo chính mà worktree trỏ tới.</param>
/// <param name="GitWorktreeName">Tên thư mục quản trị của worktree trong <c>.git/worktrees/</c>.</param>
public sealed record SandboxWorkspace(
    string WorkDir,
    string? GitCommonDir = null,
    string? GitWorktreeName = null
);

/// <param name="RunId">Định danh run (dùng đặt tên/nhãn tài nguyên); chỉ gồm chữ, số, '-', '_'.</param>
/// <param name="Workspace">Workspace sẽ được phơi cho CLI.</param>
/// <param name="Policy">Giới hạn và quyền.</param>
/// <param name="HostPassThroughEnv">Tên biến của Worker mà backend chạy trực tiếp trên host được phép chuyển tiếp (PATH, APPDATA...). Backend container bỏ qua.</param>
public sealed record SandboxSpec(
    string RunId,
    SandboxWorkspace Workspace,
    SandboxPolicy Policy,
    IReadOnlyList<string>? HostPassThroughEnv = null
);

/// <summary>Lệnh cần chạy trong sandbox: argv (không qua shell), stdin và giới hạn dung lượng đầu ra.</summary>
public sealed record SandboxCommand(
    string Executable,
    IReadOnlyList<string> Args,
    string? StdinText,
    int MaxOutputBytes
)
{
    public Action<string, string>? ObserveOutput { get; init; }
}

/// <param name="ExitCode">Mã thoát; -1 khi bị diệt vì timeout.</param>
/// <param name="OutOfMemory">Bị diệt vì vượt giới hạn RAM.</param>
/// <param name="DiskLimitExceeded">Bị diệt vì ghi vượt giới hạn đĩa.</param>
public sealed record SandboxRunResult(
    int ExitCode,
    string Stdout,
    string Stderr,
    bool TimedOut,
    TimeSpan Duration,
    bool Truncated,
    bool OutOfMemory = false,
    bool DiskLimitExceeded = false
);

/// <summary>
/// Một lần cô lập cho đúng một run: <see cref="PrepareAsync"/> dựng môi trường, <see cref="RunAsync"/> chạy lệnh,
/// <c>DisposeAsync</c> luôn huỷ mọi tài nguyên (container, job, thư mục tạm, mạng). Không dùng lại giữa các run.
/// </summary>
public interface ISandbox : IAsyncDisposable
{
    string BackendName { get; }

    Task PrepareAsync(SandboxSpec spec, CancellationToken ct);

    /// <summary>Timeout (<see cref="SandboxPolicy.TimeoutSec"/>) ⇒ result.TimedOut; huỷ qua <paramref name="ct"/> ⇒ diệt rồi ném OperationCanceledException.</summary>
    Task<SandboxRunResult> RunAsync(SandboxCommand command, CancellationToken ct);
}

/// <param name="Available">Backend dùng được trên máy này ngay bây giờ.</param>
/// <param name="Detail">Lý do (khi không dùng được) hoặc phiên bản/ghi chú (khi dùng được).</param>
/// <param name="Capabilities">Những gì sẽ thực sự được cưỡng chế nếu chọn backend này.</param>
public sealed record SandboxAvailability(
    bool Available,
    string Detail,
    SandboxCapabilities Capabilities
)
{
    public static SandboxAvailability Unavailable(string reason) =>
        new(false, reason, SandboxCapabilities.None);
}

/// <summary>Nhà máy sinh <see cref="ISandbox"/> cho một công nghệ cô lập cụ thể.</summary>
public interface ISandboxBackend
{
    /// <summary>Một trong <see cref="SandboxBackendNames"/>.</summary>
    string Name { get; }

    /// <summary>Backend không cô lập gì (chỉ cho dev): bị từ chối ở production.</summary>
    bool IsUnsandboxed { get; }

    /// <summary>Giới hạn đã biết của backend, bằng tiếng Việt, để ghi log/tài liệu.</summary>
    string Limitations { get; }

    Task<SandboxAvailability> CheckAvailabilityAsync(CancellationToken ct);

    ISandbox Create();
}
