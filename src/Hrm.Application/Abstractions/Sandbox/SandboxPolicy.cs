using System.Text;
using System.Text.RegularExpressions;

namespace Hrm.Application.Abstractions.Sandbox;

public enum SandboxNetworkMode
{
    /// <summary>Không có mạng (mặc định an toàn).</summary>
    None = 0,

    /// <summary>Chỉ được tới các domain trong allowlist (qua proxy lọc domain khi backend hỗ trợ).</summary>
    Allowlist = 1,
}

/// <summary>Chính sách mạng của một run. Domain dạng <c>api.anthropic.com</c> hoặc <c>*.example.com</c> (hậu tố).</summary>
public sealed record SandboxNetworkPolicy
{
    private static readonly Regex DomainRegex = new(
        @"^(\*\.)?([a-z0-9]([a-z0-9-]*[a-z0-9])?\.)+[a-z]{2,}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    );

    private SandboxNetworkPolicy(SandboxNetworkMode mode, IReadOnlyList<string> domains)
    {
        Mode = mode;
        AllowedDomains = domains;
    }

    public SandboxNetworkMode Mode { get; }

    /// <summary>Domain đã chuẩn hoá (chữ thường, không trùng, sắp xếp). Rỗng khi <see cref="Mode"/> là None.</summary>
    public IReadOnlyList<string> AllowedDomains { get; }

    public static SandboxNetworkPolicy None { get; } =
        new(SandboxNetworkMode.None, Array.Empty<string>());

    /// <summary>Danh sách rỗng ⇒ <see cref="None"/>. Domain sai định dạng ⇒ <see cref="ArgumentException"/>.</summary>
    public static SandboxNetworkPolicy Allowlist(IEnumerable<string> domains)
    {
        ArgumentNullException.ThrowIfNull(domains);
        var normalized = domains
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Select(Normalize)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(d => d, StringComparer.Ordinal)
            .ToList();
        return normalized.Count == 0
            ? None
            : new SandboxNetworkPolicy(SandboxNetworkMode.Allowlist, normalized);
    }

    public static string Normalize(string domain)
    {
        var value = domain.Trim().ToLowerInvariant();
        if (!DomainRegex.IsMatch(value))
        {
            throw new ArgumentException(
                $"Domain '{domain}' không hợp lệ (dạng 'host.example.com' hoặc '*.example.com').",
                nameof(domain)
            );
        }

        return value;
    }

    public override string ToString() =>
        Mode == SandboxNetworkMode.None
            ? "none"
            : "allowlist[" + string.Join(",", AllowedDomains) + "]";
}

/// <summary>Thư mục host được phơi vào sandbox. Mặc định chỉ đọc.</summary>
public sealed record SandboxMount(string HostPath, string ContainerPath, bool ReadOnly = true);

/// <summary>Biến môi trường truyền vào sandbox. Giá trị không bao giờ xuất hiện trong ToString/log.</summary>
public sealed record SandboxEnvVar(string Name, string Value)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Name = ").Append(Name).Append(", Value = ***");
        return true;
    }
}

/// <summary>
/// Giới hạn và quyền của một run trong sandbox. Mọi backend phải cố gắng thực thi tối đa những gì
/// <see cref="ISandboxBackend.CheckAvailabilityAsync"/> công bố trong <see cref="SandboxCapabilities"/>.
/// </summary>
/// <param name="Profile">Nhãn hồ sơ ("standard", "strict") để ghi log.</param>
/// <param name="Cpu">Số core tối đa (có thể lẻ).</param>
/// <param name="MemoryMb">RAM tối đa (MB), không swap.</param>
/// <param name="TimeoutSec">Thời gian chạy tối đa (giây).</param>
/// <param name="MaxProcesses">Số process/thread-task tối đa trong sandbox.</param>
/// <param name="DiskMb">Dung lượng ghi tối đa (workspace + thư mục tạm), MB.</param>
/// <param name="Network">Chính sách mạng.</param>
/// <param name="ReadOnlyMounts">Thư mục host phơi thêm vào sandbox (chỉ đọc).</param>
/// <param name="Env">Biến môi trường (API key đúng nhà cung cấp...) truyền cho đúng run này.</param>
public sealed record SandboxPolicy(
    string Profile,
    double Cpu,
    int MemoryMb,
    int TimeoutSec,
    int MaxProcesses,
    int DiskMb,
    SandboxNetworkPolicy Network,
    IReadOnlyList<SandboxMount> ReadOnlyMounts,
    IReadOnlyList<SandboxEnvVar> Env
)
{
    /// <summary>Tên biến môi trường (không kèm giá trị) — an toàn để ghi nhật ký.</summary>
    public IReadOnlyList<string> EnvNames => Env.Select(e => e.Name).ToList();

    public void Validate()
    {
        if (Cpu <= 0)
            throw new ArgumentOutOfRangeException(nameof(Cpu), "Cpu phải > 0.");
        if (MemoryMb <= 0)
            throw new ArgumentOutOfRangeException(nameof(MemoryMb), "MemoryMb phải > 0.");
        if (TimeoutSec <= 0)
            throw new ArgumentOutOfRangeException(nameof(TimeoutSec), "TimeoutSec phải > 0.");
        if (MaxProcesses <= 0)
            throw new ArgumentOutOfRangeException(nameof(MaxProcesses), "MaxProcesses phải > 0.");
        if (DiskMb <= 0)
            throw new ArgumentOutOfRangeException(nameof(DiskMb), "DiskMb phải > 0.");
    }

    /// <summary>Mô tả ngắn gọn cho log; chỉ chứa tên biến môi trường.</summary>
    public string Describe() =>
        $"profile={Profile}, cpu={Cpu:0.##}, memoryMb={MemoryMb}, timeoutSec={TimeoutSec}, maxProcesses={MaxProcesses}, diskMb={DiskMb}, "
        + $"network={Network}, readOnlyMounts={ReadOnlyMounts.Count}, env=[{string.Join(",", EnvNames)}]";
}
