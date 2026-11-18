using System.Globalization;
using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Sandbox;

namespace Hrm.Infrastructure.Sandbox.Docker;

/// <summary>Nhãn gắn vào mọi tài nguyên docker do sandbox tạo; reaper dọn theo nhãn.</summary>
public static class DockerSandboxLabels
{
    public const string Marker = "hrm.sandbox";
    public const string Run = "hrm.sandbox.run";
    public const string Kind = "hrm.sandbox.kind";
    public const string Deadline = "hrm.sandbox.deadline";
    public const string Owner = "hrm.sandbox.owner";

    public const string KindRun = "run";
    public const string KindProxy = "proxy";
    public const string KindNetwork = "network";
}

/// <param name="ContainerName">Tên container (duy nhất theo run).</param>
/// <param name="Network">"none" hoặc tên mạng nội bộ có proxy.</param>
/// <param name="ProxyUrl">http://proxy:3128 khi Allowlist; null khi mạng None.</param>
/// <param name="DeadlineUnix">Mốc quá hạn (giây Unix) gắn vào nhãn cho reaper.</param>
/// <param name="SecretEnvNames">Tên biến bí mật: truyền bằng <c>-e NAME</c> (giá trị lấy từ môi trường process docker client, không nằm trên argv).</param>
public sealed record DockerRunSpec(
    string ContainerName,
    string Image,
    string RunId,
    string User,
    SandboxWorkspace Workspace,
    SandboxPolicy Policy,
    SandboxCommand Command,
    string Network,
    string? ProxyUrl,
    long DeadlineUnix,
    string Owner,
    IReadOnlyList<string> SecretEnvNames,
    IReadOnlyDictionary<string, string> StaticEnv,
    bool UseTimeoutBackstop,
    int BackstopGraceSeconds,
    string GitUserName,
    string GitUserEmail
);

/// <summary>Dịch đường dẫn Worker sang đường dẫn host cho nguồn bind mount (khớp tiền tố dài nhất theo ranh giới thư mục).</summary>
public static class DockerPathMapper
{
    public static string Map(string path, IReadOnlyList<DockerPathMappingOptions> mappings)
    {
        if (string.IsNullOrEmpty(path) || mappings.Count == 0)
        {
            return path;
        }

        var normalized = Normalize(path);
        DockerPathMappingOptions? best = null;
        var bestLength = -1;
        foreach (var mapping in mappings)
        {
            if (
                string.IsNullOrWhiteSpace(mapping.WorkerPath)
                || string.IsNullOrWhiteSpace(mapping.HostPath)
            )
            {
                continue;
            }

            var prefix = Normalize(mapping.WorkerPath);
            var matches =
                string.Equals(normalized, prefix, StringComparison.Ordinal)
                || normalized.StartsWith(prefix + "/", StringComparison.Ordinal);
            if (matches && prefix.Length > bestLength)
            {
                best = mapping;
                bestLength = prefix.Length;
            }
        }

        if (best is null)
        {
            return path;
        }

        var rest = normalized[bestLength..];
        return best.HostPath.TrimEnd('/', '\\') + rest;
    }

    private static string Normalize(string path) => path.Replace('\\', '/').TrimEnd('/');
}

/// <summary>
/// Dựng argv của <c>docker run</c> cho một run. Thuần (không I/O) nên kiểm thử được mọi cờ bảo mật không cần Docker:
/// rootfs chỉ đọc, cap-drop ALL, no-new-privileges, user không root, giới hạn RAM/CPU/PID, mạng none hoặc mạng nội bộ,
/// chỉ mount workspace (+ .git chung với hooks/config chỉ đọc) và các mount chỉ-đọc đã khai báo; không mount docker.sock.
/// </summary>
public static class DockerRunArgsBuilder
{
    public const string WorkspaceMountPath = "/workspace";
    public const string GitCommonMountPath = "/repo-git";
    public const string HomePath = "/home/runner";

    private static readonly Regex NameRegex = new(
        @"^[A-Za-z0-9][A-Za-z0-9_.-]{0,127}$",
        RegexOptions.Compiled
    );
    private static readonly Regex UserRegex = new(
        @"^[1-9][0-9]*(:[1-9][0-9]*)?$",
        RegexOptions.Compiled
    );
    private static readonly Regex ContainerPathRegex = new(
        @"^/[A-Za-z0-9_./-]*$",
        RegexOptions.Compiled
    );

    public static List<string> Build(DockerRunSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ValidateSpec(spec);
        var args = BaseArgs(spec);

        AddLabels(args, spec);
        AddMounts(args, spec);
        AddEnv(args, spec);

        args.Add(spec.Image);

        if (spec.UseTimeoutBackstop)
        {
            // Chốt chặn trong container: nếu Worker sập, lệnh vẫn tự chết sau TimeoutSec + grace.
            var limit = spec.Policy.TimeoutSec + Math.Max(0, spec.BackstopGraceSeconds);
            args.Add("timeout");
            args.Add("--kill-after=5");
            args.Add(limit.ToString(CultureInfo.InvariantCulture));
        }

        args.Add(ContainerExecutable(spec.Command.Executable));
        args.AddRange(spec.Command.Args);
        return args;
    }

    private static void ValidateSpec(DockerRunSpec spec)
    {
        Require(
            NameRegex.IsMatch(spec.ContainerName),
            $"Tên container '{spec.ContainerName}' không hợp lệ."
        );
        Require(
            !string.IsNullOrWhiteSpace(spec.Image)
                && !spec.Image.StartsWith('-')
                && !spec.Image.Any(char.IsWhiteSpace),
            "Tên image không hợp lệ."
        );
        Require(
            UserRegex.IsMatch(spec.User),
            $"User '{spec.User}' không hợp lệ hoặc là root (uid 0 bị từ chối)."
        );
        Require(!string.IsNullOrWhiteSpace(spec.Command.Executable), "Executable trống.");
    }

    private static List<string> BaseArgs(DockerRunSpec spec)
    {
        var policy = spec.Policy;
        var memory = policy.MemoryMb.ToString(CultureInfo.InvariantCulture) + "m";
        var tmpfsSize = Math.Max(16, policy.DiskMb).ToString(CultureInfo.InvariantCulture) + "m";
        var cpus = policy.Cpu.ToString("0.###", CultureInfo.InvariantCulture);

        return new List<string>
        {
            "run",
            "--name",
            spec.ContainerName,
            "--pull",
            "never",
            "--init",
            "-i",
            "--read-only",
            "--cap-drop",
            "ALL",
            "--security-opt",
            "no-new-privileges:true",
            "--user",
            spec.User,
            "--hostname",
            "sandbox",
            "--network",
            spec.Network,
            "--memory",
            memory,
            "--memory-swap",
            memory,
            "--cpus",
            cpus,
            "--pids-limit",
            policy.MaxProcesses.ToString(CultureInfo.InvariantCulture),
            "--ulimit",
            "nofile=4096:4096",
            "--ulimit",
            "core=0",
            "--log-driver",
            "json-file",
            "--log-opt",
            "max-size=1m",
            "--log-opt",
            "max-file=1",
            "--tmpfs",
            $"/tmp:rw,exec,nosuid,nodev,size={tmpfsSize}",
            "--tmpfs",
            $"{HomePath}:rw,exec,nosuid,nodev,mode=1777,size={tmpfsSize}",
            "--workdir",
            WorkspaceMountPath,
        };
    }

    /// <summary>Executable chạy trong container được tìm theo PATH của image: bỏ đường dẫn host và đuôi .exe/.cmd/.bat.</summary>
    public static string ContainerExecutable(string executable)
    {
        var normalized = executable.Replace('\\', '/');
        var name = normalized[(normalized.LastIndexOf('/') + 1)..];
        foreach (var ext in new[] { ".exe", ".cmd", ".bat" })
        {
            if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
            {
                name = name[..^ext.Length];
                break;
            }
        }

        return name;
    }

    private static void AddLabels(List<string> args, DockerRunSpec spec)
    {
        void Label(string key, string value)
        {
            args.Add("--label");
            args.Add($"{key}={value}");
        }

        Label(DockerSandboxLabels.Marker, "1");
        Label(DockerSandboxLabels.Kind, DockerSandboxLabels.KindRun);
        Label(DockerSandboxLabels.Run, spec.RunId);
        Label(
            DockerSandboxLabels.Deadline,
            spec.DeadlineUnix.ToString(CultureInfo.InvariantCulture)
        );
        Label(DockerSandboxLabels.Owner, spec.Owner);
    }

    private static void AddMounts(List<string> args, DockerRunSpec spec)
    {
        void Mount(string source, string target, bool readOnly)
        {
            RequireSafeHostPath(source);
            Require(
                ContainerPathRegex.IsMatch(target),
                $"Đường dẫn trong container '{target}' không hợp lệ."
            );
            args.Add("--mount");
            args.Add(
                $"type=bind,source={source},target={target}"
                    + (readOnly ? ",readonly" : string.Empty)
            );
        }

        Mount(spec.Workspace.WorkDir, WorkspaceMountPath, readOnly: false);

        if (spec.Workspace.GitCommonDir is { } common)
        {
            Mount(common, GitCommonMountPath, readOnly: false);
            // hooks/config chỉ đọc: CLI không được cài hook hay sửa cấu hình git mà Worker (trên host) sẽ chạy/đọc sau này.
            Mount(Path.Combine(common, "hooks"), GitCommonMountPath + "/hooks", readOnly: true);
            Mount(Path.Combine(common, "config"), GitCommonMountPath + "/config", readOnly: true);
        }

        foreach (var mount in spec.Policy.ReadOnlyMounts)
        {
            RequireSafeExtraTarget(mount.ContainerPath);
            Mount(mount.HostPath, mount.ContainerPath, readOnly: true);
        }
    }

    private static void AddEnv(List<string> args, DockerRunSpec spec)
    {
        Env(args, "HOME", HomePath);
        Env(args, "TMPDIR", "/tmp");
        Env(args, "USER", "runner");
        AddGitEnv(args, spec);

        foreach (var (name, value) in spec.StaticEnv.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            Env(args, name, value);
        }

        if (spec.ProxyUrl is { } proxy)
        {
            AddProxyEnv(args, proxy);
        }

        // Bí mật: chỉ truyền TÊN; docker lấy giá trị từ môi trường của process client nên không lộ trong `ps`/argv/log.
        foreach (var name in spec.SecretEnvNames.OrderBy(n => n, StringComparer.Ordinal))
        {
            Require(
                SandboxEnvironmentVariables.IsValidName(name),
                $"Tên biến môi trường '{name}' không hợp lệ."
            );
            args.Add("-e");
            args.Add(name);
        }
    }

    private static void Env(List<string> args, string name, string value)
    {
        Require(
            SandboxEnvironmentVariables.IsValidName(name),
            $"Tên biến môi trường '{name}' không hợp lệ."
        );
        Require(
            !value.Contains('\n') && !value.Contains('\r') && !value.Contains('\0'),
            $"Giá trị biến '{name}' chứa ký tự điều khiển."
        );
        args.Add("-e");
        args.Add($"{name}={value}");
    }

    private static void AddGitEnv(List<string> args, DockerRunSpec spec)
    {
        if (
            spec.Workspace.GitWorktreeName is { } worktree
            && spec.Workspace.GitCommonDir is not null
        )
        {
            Require(NameRegex.IsMatch(worktree), $"Tên worktree '{worktree}' không hợp lệ.");
            Env(args, "GIT_DIR", $"{GitCommonMountPath}/worktrees/{worktree}");
            Env(args, "GIT_WORK_TREE", WorkspaceMountPath);
        }

        // Không có ~/.gitconfig của người dùng: đặt danh tính và bỏ kiểm tra "dubious ownership" (uid trong container có thể khác chủ thư mục).
        Env(args, "GIT_AUTHOR_NAME", spec.GitUserName);
        Env(args, "GIT_COMMITTER_NAME", spec.GitUserName);
        Env(args, "GIT_AUTHOR_EMAIL", spec.GitUserEmail);
        Env(args, "GIT_COMMITTER_EMAIL", spec.GitUserEmail);
        Env(args, "GIT_CONFIG_COUNT", "1");
        Env(args, "GIT_CONFIG_KEY_0", "safe.directory");
        Env(args, "GIT_CONFIG_VALUE_0", "*");
        Env(args, "GIT_TERMINAL_PROMPT", "0");
    }

    private static void AddProxyEnv(List<string> args, string proxy)
    {
        foreach (
            var name in new[]
            {
                "HTTPS_PROXY",
                "https_proxy",
                "HTTP_PROXY",
                "http_proxy",
                "ALL_PROXY",
                "all_proxy",
            }
        )
        {
            Env(args, name, proxy);
        }

        Env(args, "NO_PROXY", string.Empty);
        Env(args, "no_proxy", string.Empty);
        Env(args, "NODE_USE_ENV_PROXY", "1");
    }

    private static void RequireSafeHostPath(string path)
    {
        Require(!string.IsNullOrWhiteSpace(path), "Đường dẫn mount trống.");
        Require(
            !path.Contains(',')
                && !path.Contains('"')
                && !path.Contains('\n')
                && !path.Contains('\r')
                && !path.Contains('\0'),
            "Đường dẫn mount chứa ký tự không hợp lệ."
        );
        var lower = path.Replace('\\', '/').TrimEnd('/').ToLowerInvariant();
        var segments = lower.Split('/', StringSplitOptions.RemoveEmptyEntries);
        Require(
            segments.Length >= 2
                && !segments.Any(part => part is "." or "..")
                && !path.StartsWith("//", StringComparison.Ordinal)
                && !path.StartsWith(@"\\", StringComparison.Ordinal),
            "Không mount root, thư mục host cấp cao hoặc đường dẫn có thành phần . / ..."
        );
        Require(
            !lower.Contains("docker.sock")
                && !lower.Contains("docker_engine")
                && !lower.Contains("containerd.sock"),
            "Không bao giờ mount socket của container runtime vào sandbox."
        );
    }

    private static void RequireSafeExtraTarget(string path)
    {
        Require(
            ContainerPathRegex.IsMatch(path),
            "Đường dẫn mount thêm trong container không hợp lệ."
        );
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        Require(
            segments.Length > 0 && !segments.Any(part => part is "." or ".."),
            "Không mount root hoặc đường dẫn đi lùi trong container."
        );
        // Không cho cấu hình đè lên workspace writable, Git metadata, tmpfs, home riêng và virtual filesystem.
        var reserved = new[]
        {
            WorkspaceMountPath,
            GitCommonMountPath,
            "/tmp",
            "/home",
            "/etc",
            "/proc",
            "/sys",
            "/dev",
            "/run",
        };
        Require(
            !reserved.Any(root =>
                path == root
                || path.StartsWith(root + "/", StringComparison.Ordinal)
                || root.StartsWith(path.TrimEnd('/') + "/", StringComparison.Ordinal)
            ),
            "Mount thêm không được ghi đè vùng cách ly hoặc hệ thống của container."
        );
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new SandboxPolicyViolationException(message);
        }
    }
}
