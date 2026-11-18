using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Sandbox;

namespace Hrm.Infrastructure.Sandbox;

/// <summary>Không có backend nào dùng được, hoặc backend được yêu cầu không khả dụng. Là InvalidOperationException để executor báo "AI CLI could not run".</summary>
public sealed class SandboxUnavailableException : InvalidOperationException
{
    public SandboxUnavailableException(string message)
        : base(message) { }
}

/// <summary>Cấu hình/chính sách cô lập bị vi phạm (ví dụ NoSandbox ở production).</summary>
public sealed class SandboxPolicyViolationException : InvalidOperationException
{
    public SandboxPolicyViolationException(string message)
        : base(message) { }
}

/// <summary>Tên môi trường triển khai, dùng để từ chối NoSandbox ở production.</summary>
public interface ISandboxEnvironment
{
    string Name { get; }

    bool IsProduction { get; }
}

public sealed class SandboxEnvironment : ISandboxEnvironment
{
    public SandboxEnvironment(string? name)
    {
        // Theo quy ước .NET: không đặt môi trường ⇒ Production.
        Name = string.IsNullOrWhiteSpace(name) ? "Production" : name.Trim();
    }

    public string Name { get; }

    public bool IsProduction =>
        string.Equals(Name, "Production", StringComparison.OrdinalIgnoreCase);

    /// <summary>Đọc DOTNET_ENVIRONMENT / ASPNETCORE_ENVIRONMENT; Worker/Api nên đăng ký bản dùng IHostEnvironment thật.</summary>
    public static SandboxEnvironment FromProcessEnvironment() =>
        new(
            Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT")
                ?? Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT")
        );
}

/// <summary>Biến môi trường: tên hợp lệ và biến "của host" (đường dẫn, profile) không được đưa vào container.</summary>
public static partial class SandboxEnvironmentVariables
{
    private static readonly HashSet<string> HostLocalNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "PATH",
        "PATHEXT",
        "SystemRoot",
        "SystemDrive",
        "windir",
        "ComSpec",
        "HOME",
        "USERPROFILE",
        "TEMP",
        "TMP",
        "TMPDIR",
        "LANG",
        "APPDATA",
        "LOCALAPPDATA",
        "ProgramData",
        "ProgramFiles",
        "ProgramFiles(x86)",
        "ProgramW6432",
        "ALLUSERSPROFILE",
        "PUBLIC",
        "HOMEDRIVE",
        "HOMEPATH",
        "USERNAME",
        "COMPUTERNAME",
        "NODE_PATH",
        "SHELL",
        "PWD",
        "OLDPWD",
        "USER",
        "LOGNAME",
    };

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex NameRegex();

    public static bool IsValidName(string? name) =>
        !string.IsNullOrEmpty(name) && NameRegex().IsMatch(name);

    /// <summary>Biến chỉ có nghĩa trên host (đường dẫn, profile người dùng): không bao giờ truyền vào container.</summary>
    public static bool IsHostLocal(string name) =>
        HostLocalNames.Contains(name)
        || name.StartsWith("XDG_", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("DOCKER_", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Đọc <c>.git</c> của worktree để biết repo chính nằm đâu: sandbox container chỉ mount workspace nên cần thêm
/// thư mục <c>.git</c> chung để CLI chạy được <c>git commit</c>.
/// </summary>
public static class GitWorktreeLayout
{
    /// <summary>Trả về workspace kèm GitCommonDir/GitWorktreeName nếu <paramref name="workDir"/> là git worktree (<c>.git</c> là file "gitdir: ...").</summary>
    public static SandboxWorkspace Describe(string workDir)
    {
        var plain = new SandboxWorkspace(workDir);
        var gitFile = Path.Combine(workDir, ".git");
        if (!File.Exists(gitFile))
        {
            return plain;
        }

        string firstLine;
        try
        {
            firstLine = File.ReadLines(gitFile).FirstOrDefault() ?? string.Empty;
        }
        catch (IOException)
        {
            return plain;
        }

        const string prefix = "gitdir:";
        if (!firstLine.StartsWith(prefix, StringComparison.Ordinal))
        {
            return plain;
        }

        // gitdir: <common>/worktrees/<name>  (dấu phân cách có thể là / hoặc \ tuỳ nền tảng tạo ra)
        var target = firstLine[prefix.Length..].Trim().Replace('\\', '/').TrimEnd('/');
        var marker = "/worktrees/";
        var index = target.LastIndexOf(marker, StringComparison.Ordinal);
        if (index <= 0)
        {
            return plain;
        }

        var name = target[(index + marker.Length)..];
        if (name.Length == 0 || name.Contains('/'))
        {
            return plain;
        }

        var commonDir = target[..index];
        // Trên host Windows đường dẫn đã ở dạng 'C:/...': Path.GetFullPath chuẩn hoá dấu phân cách.
        var full = Path.GetFullPath(commonDir);
        return Directory.Exists(full) ? new SandboxWorkspace(workDir, full, name) : plain;
    }
}
