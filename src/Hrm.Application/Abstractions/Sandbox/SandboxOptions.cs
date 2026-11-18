using Hrm.Application.Abstractions.Routing;

namespace Hrm.Application.Abstractions.Sandbox;

/// <summary>Giới hạn tài nguyên của một hồ sơ cô lập.</summary>
public sealed class SandboxLimits
{
    public double Cpu { get; set; } = 2;

    public int MemoryMb { get; set; } = 4096;

    public int MaxProcesses { get; set; } = 512;

    public int DiskMb { get; set; } = 4096;

    public SandboxLimits Clone() =>
        new()
        {
            Cpu = Cpu,
            MemoryMb = MemoryMb,
            MaxProcesses = MaxProcesses,
            DiskMb = DiskMb,
        };
}

public sealed class SandboxMountOptions
{
    public string HostPath { get; set; } = string.Empty;

    public string ContainerPath { get; set; } = string.Empty;
}

/// <summary>
/// Ánh xạ đường dẫn nhìn từ Worker sang đường dẫn nhìn từ docker daemon. Cần khi Worker chạy TRONG container và dùng
/// docker của host: nguồn bind mount do daemon phân giải trên host, không phải trong container Worker.
/// </summary>
public sealed class DockerPathMappingOptions
{
    /// <summary>Tiền tố đường dẫn Worker nhìn thấy (ví dụ <c>/workspaces</c>).</summary>
    public string WorkerPath { get; set; } = string.Empty;

    /// <summary>Đường dẫn tương ứng trên host (ví dụ <c>/var/lib/docker/volumes/hrm_workspaces/_data</c>).</summary>
    public string HostPath { get; set; } = string.Empty;
}

public sealed class DockerSandboxOptions
{
    /// <summary>Danh sách ánh xạ đường dẫn Worker → host; để trống khi Worker chạy trực tiếp trên host của docker.</summary>
    public List<DockerPathMappingOptions> PathMappings { get; set; } = new();

    /// <summary>Lệnh docker CLI (tên hoặc đường dẫn tuyệt đối). Không bao giờ chạy qua shell.</summary>
    public string Executable { get; set; } = "docker";

    /// <summary>Ảnh dựng từ <c>docker/ai-cli-runner/Dockerfile</c>. Không tự pull (<c>--pull never</c>).</summary>
    public string Image { get; set; } = "hrm/ai-cli-runner:latest";

    /// <summary>Ảnh chạy sidecar proxy lọc domain; rỗng = dùng chính <see cref="Image"/> (có node + filter-proxy.js).</summary>
    public string ProxyImage { get; set; } = string.Empty;

    public int ProxyPort { get; set; } = 3128;

    /// <summary>"auto" = uid:gid của Worker trên Linux, 10001:10001 ở nơi khác. Luôn bị từ chối nếu là root (0).</summary>
    public string User { get; set; } = "auto";

    /// <summary>Bọc lệnh bằng <c>timeout</c> trong container: chốt chặn cuối cùng nếu Worker sập giữa run.</summary>
    public bool UseTimeoutBackstop { get; set; } = true;

    public int BackstopGraceSeconds { get; set; } = 30;

    /// <summary>Thời gian tối đa cho các lệnh điều khiển docker (create network, rm, inspect...).</summary>
    public int ControlCommandTimeoutSeconds { get; set; } = 60;

    /// <summary>Chờ sidecar proxy sẵn sàng tối đa bấy nhiêu giây.</summary>
    public int ProxyStartTimeoutSeconds { get; set; } = 20;

    /// <summary>Biến môi trường tĩnh, không bí mật, đặt trong container (ví dụ tắt telemetry/tự cập nhật của CLI).</summary>
    public Dictionary<string, string> ExtraEnv { get; set; } =
        new()
        {
            ["CI"] = "1",
            ["DISABLE_AUTOUPDATER"] = "1",
            ["DISABLE_TELEMETRY"] = "1",
            ["DISABLE_ERROR_REPORTING"] = "1",
            ["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"] = "1",
            ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1",
            ["DOTNET_NOLOGO"] = "1",
        };
}

public sealed class BubblewrapSandboxOptions
{
    public string Executable { get; set; } = "bwrap";

    /// <summary>Thư mục host chỉ-đọc cần thêm (ví dụ nơi cài node nằm ngoài /usr). Thư mục chứa executable của CLI được tự thêm.</summary>
    public List<string> ExtraReadOnlyPaths { get; set; } = new();

    /// <summary>Dùng <c>systemd-run --user --scope</c> (cgroup v2) để ép RAM/process/CPU khi khả dụng.</summary>
    public bool UseSystemdScope { get; set; } = true;
}

public sealed class SandboxReaperOptions
{
    public bool Enabled { get; set; } = true;

    public int IntervalMinutes { get; set; } = 5;

    /// <summary>Tài nguyên chỉ bị dọn sau khi quá hạn (deadline của run) thêm bấy nhiêu giây.</summary>
    public int GraceSeconds { get; set; } = 60;

    /// <summary>Thư mục tạm của sandbox (scratch) cũ hơn mức này bị xoá.</summary>
    public int ScratchMaxAgeMinutes { get; set; } = 240;
}

public sealed class SandboxOptions
{
    public const string SectionName = "Sandbox";

    /// <summary>Auto | Docker | Bubblewrap | JobObject | None. Backend chỉ định rõ không bao giờ tự lùi về backend khác.</summary>
    public string Backend { get; set; } = SandboxBackendNames.Auto;

    public static readonly IReadOnlyList<string> DefaultPriority = new[]
    {
        SandboxBackendNames.Docker,
        SandboxBackendNames.Bubblewrap,
        SandboxBackendNames.JobObject,
    };

    /// <summary>
    /// Thứ tự ưu tiên/dự phòng khi <see cref="Backend"/> là Auto. Để trống ⇒ <see cref="DefaultPriority"/>
    /// (không đặt mặc định trong list vì config binder sẽ nối thêm vào danh sách có sẵn).
    /// </summary>
    public List<string> Priority { get; set; } = new();

    public IReadOnlyList<string> EffectivePriority =>
        Priority.Count > 0 ? Priority : DefaultPriority;

    /// <summary>
    /// Cho phép chạy không cô lập (NoSandbox) — chỉ ngoài production. <c>Backend = None</c> tự nó cũng là sự đồng ý rõ ràng.
    /// Ở production NoSandbox luôn bị từ chối, bất kể cấu hình.
    /// </summary>
    public bool AllowNoSandbox { get; set; }

    /// <summary>Gốc thư mục tạm riêng cho từng run (workspace rỗng cho run không cần file, TEMP riêng...).</summary>
    public string ScratchRoot { get; set; } = Path.Combine(Path.GetTempPath(), "hrm-sandbox");

    /// <summary>Tần suất đo dung lượng workspace để ép DiskMb.</summary>
    public int DiskCheckIntervalSeconds { get; set; } = 3;

    /// <summary>Thời gian cache kết quả kiểm tra khả dụng của backend.</summary>
    public int AvailabilityCacheSeconds { get; set; } = 60;

    /// <summary>Giới hạn theo tier (T0..T4). Tier không khai báo dùng T1.</summary>
    public Dictionary<ModelTier, SandboxLimits> TierLimits { get; set; } =
        new()
        {
            [ModelTier.T0] = new()
            {
                Cpu = 1,
                MemoryMb = 2048,
                MaxProcesses = 256,
                DiskMb = 2048,
            },
            [ModelTier.T1] = new()
            {
                Cpu = 1,
                MemoryMb = 2048,
                MaxProcesses = 256,
                DiskMb = 2048,
            },
            [ModelTier.T2] = new()
            {
                Cpu = 2,
                MemoryMb = 4096,
                MaxProcesses = 512,
                DiskMb = 4096,
            },
            [ModelTier.T3] = new()
            {
                Cpu = 4,
                MemoryMb = 8192,
                MaxProcesses = 1024,
                DiskMb = 8192,
            },
            [ModelTier.T4] = new()
            {
                Cpu = 4,
                MemoryMb = 8192,
                MaxProcesses = 1024,
                DiskMb = 8192,
            },
        };

    /// <summary>Trần cho hồ sơ strict (vùng nhạy cảm): giới hạn thực tế = min(tier, trần này).</summary>
    public SandboxLimits StrictLimits { get; set; } =
        new()
        {
            Cpu = 2,
            MemoryMb = 4096,
            MaxProcesses = 256,
            DiskMb = 2048,
        };

    // Plan 041: lấy từ ConnectAI ProviderCatalog (một nơi duy nhất biết CLI nói chuyện với host nào). amazon-q và ollama
    // KHÔNG có mặc định: đặt Sandbox:ProviderDomains:<cli> (endpoint Amazon Q / máy chủ Ollama phụ thuộc môi trường).
    public static readonly IReadOnlyDictionary<string, string[]> DefaultProviderDomains =
        ConnectAI.Catalog.ProviderCatalog.KnownClis.ToDictionary(
            cli => cli,
            cli => ConnectAI.Catalog.ProviderCatalog.HostsForCli(cli).ToArray(),
            StringComparer.OrdinalIgnoreCase
        );

    /// <summary>
    /// Domain API của từng AI CLI (khoá = tên CLI), ghi đè mặc định <see cref="DefaultProviderDomains"/> theo từng CLI
    /// (ví dụ trỏ tới endpoint Bedrock/Azure). CLI không có mục nào ⇒ không có mạng.
    /// </summary>
    public Dictionary<string, List<string>> ProviderDomains { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<string> DomainsFor(string cli)
    {
        if (ProviderDomains.TryGetValue(cli, out var configured))
        {
            return configured;
        }

        return DefaultProviderDomains.TryGetValue(cli, out var builtIn)
            ? builtIn
            : Array.Empty<string>();
    }

    /// <summary>Domain thêm cho hồ sơ standard (ví dụ <c>api.nuget.org</c>). Hồ sơ strict KHÔNG nhận các domain này.</summary>
    public List<string> ExtraAllowedDomains { get; set; } = new();

    /// <summary>Thư mục host chỉ-đọc phơi thêm cho hồ sơ standard (ví dụ cache gói). Hồ sơ strict không mount gì ngoài workspace.</summary>
    public List<SandboxMountOptions> ReadOnlyMounts { get; set; } = new();

    /// <summary>Danh tính git trong sandbox (không có ~/.gitconfig của người dùng).</summary>
    public string GitUserName { get; set; } = "HRM AI Agent";

    public string GitUserEmail { get; set; } = "ai-agent@hrm.invalid";

    public DockerSandboxOptions Docker { get; set; } = new();

    public BubblewrapSandboxOptions Bubblewrap { get; set; } = new();

    public SandboxReaperOptions Reaper { get; set; } = new();
}
