using System.Diagnostics;
using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Sandbox;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Application.Features.Guardrails;
using Hrm.Application.Features.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Sandbox;

/// <summary>
/// <see cref="IAiCliRunner"/> chạy CLI bên trong sandbox: adapter dựng argv/stdin/env như cũ, còn việc thực thi
/// giao cho <see cref="ISandbox"/> của backend được chọn với <see cref="SandboxPolicy"/> suy ra từ tier/vùng nhạy cảm.
/// Cam kết: sandbox luôn được huỷ (finally) dù thành công, lỗi, timeout hay huỷ request.
/// </summary>
public sealed class SandboxedAiCliRunner : IAiCliRunner
{
    private readonly IOptionsMonitor<AiCliOptions> _aiCliOptions;
    private readonly IOptionsMonitor<SandboxOptions> _sandboxOptions;
    private readonly IOptions<WorkspaceOptions> _workspaceOptions;
    private readonly IReadOnlyDictionary<string, IAiCliAdapter> _adapters;
    private readonly SandboxBackendSelector _selector;
    private readonly ILogger<SandboxedAiCliRunner> _logger;
    private readonly IOutputRedactor _redactor;

    public SandboxedAiCliRunner(
        IOptionsMonitor<AiCliOptions> aiCliOptions,
        IOptionsMonitor<SandboxOptions> sandboxOptions,
        IOptions<WorkspaceOptions> workspaceOptions,
        IEnumerable<IAiCliAdapter> adapters,
        SandboxBackendSelector selector,
        ILogger<SandboxedAiCliRunner> logger,
        IOutputRedactor? redactor = null
    )
    {
        _aiCliOptions = aiCliOptions;
        _sandboxOptions = sandboxOptions;
        _workspaceOptions = workspaceOptions;
        _selector = selector;
        _logger = logger;
        _redactor = redactor ?? new DefaultOutputRedactor();
        var map = new Dictionary<string, IAiCliAdapter>(StringComparer.OrdinalIgnoreCase);
        foreach (var adapter in adapters)
        {
            map[adapter.Name] = adapter;
        }

        _adapters = map;
    }

    public async Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();

        var aiOptions = _aiCliOptions.CurrentValue;
        var sandboxOptions = _sandboxOptions.CurrentValue;
        var (provider, adapter) = ResolveAdapter(aiOptions, request);

        request = request with
        {
            Prompt = _redactor.Redact(UntrustedData.Sanitize(request.Prompt)),
        };
        var invocation = adapter.Build(request, provider);
        var selection = await _selector.SelectAsync(ct).ConfigureAwait(false);
        var repository = Hrm.Application.Abstractions.MultiRepo.RepoInvocationContext.Current;
        RequireBaselineIsolation(request, selection, repository);

        var runId = Guid.NewGuid().ToString("N");
        string? scratchDir = null;
        try
        {
            var workspace = ResolveWorkspace(
                request.WorkDir,
                sandboxOptions,
                runId,
                out scratchDir
            );
            var env = BuildPolicyEnv(
                provider,
                request,
                invocation,
                selection.Backend.IsUnsandboxed
            );
            if (repository?.CredentialVariables is { } blocked)
                env = env.Where(v => !blocked.Contains(v.Name, StringComparer.Ordinal)).ToArray();
            var policy = SandboxPolicyResolver.Resolve(
                sandboxOptions,
                new SandboxPolicyInput(request.Cli, request.Sandbox(), request.Timeout, env)
            );
            RequireNetworkEnforcement(request, selection, policy, repository);
            var spec = new SandboxSpec(runId, workspace, policy, PassThroughEnv(provider, request));

            // Chỉ ghi TÊN biến môi trường, không bao giờ ghi giá trị; không ghi prompt/args.
            _logger.LogInformation(
                "Sandbox run {RunId}: backend {Backend}, cli {Cli} ({Executable}), workspace {WorkDir}, {Policy}",
                runId,
                selection.Backend.Name,
                request.Cli,
                invocation.Executable,
                workspace.WorkDir,
                policy.Describe()
            );
            WarnUnenforced(selection, policy);

            var command = new SandboxCommand(
                invocation.Executable,
                invocation.Args,
                invocation.StdinText,
                Math.Max(0, aiOptions.MaxOutputBytes)
            )
            {
                ObserveOutput = request.ObserveOutput,
            };
            return await RunInSandboxAsync(selection, spec, command, ct).ConfigureAwait(false);
        }
        finally
        {
            DeleteScratch(scratchDir);
        }
    }

    private (AiCliProviderOptions Provider, IAiCliAdapter Adapter) ResolveAdapter(
        AiCliOptions aiOptions,
        AiCliRequest request
    )
    {
        var provider =
            FindProvider(aiOptions, request.Cli)
            ?? throw new InvalidOperationException(
                $"AI CLI '{request.Cli}' is not configured (missing section {AiCliOptions.SectionName}:Providers:{request.Cli})."
            );
        if (!_adapters.TryGetValue(request.Cli, out var adapter))
        {
            throw new InvalidOperationException(
                $"No IAiCliAdapter registered for AI CLI '{request.Cli}'."
            );
        }

        if (request.Timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                "AiCliRequest.Timeout must be positive."
            );
        }
        return (provider, adapter);
    }

    private static void RequireBaselineIsolation(
        AiCliRequest request,
        SandboxSelection selection,
        Hrm.Application.Abstractions.MultiRepo.RepoInvocation? repository
    )
    {
        if (
            request.ToolPolicy == AiCliToolPolicy.NoTools
            && (
                selection.Backend.IsUnsandboxed
                || !selection.Availability.Capabilities.HasFlag(
                    SandboxCapabilities.FilesystemIsolation
                        | SandboxCapabilities.EnvironmentIsolation
                )
            )
        )
            throw new SandboxPolicyViolationException(
                "Text-only CLI requires filesystem and environment isolation."
            );
        if (
            repository is not null
            && (
                selection.Backend.IsUnsandboxed
                || !selection.Availability.Capabilities.HasFlag(
                    SandboxCapabilities.FilesystemIsolation
                        | SandboxCapabilities.EnvironmentIsolation
                        | SandboxCapabilities.NetworkIsolation
                )
            )
        )
            throw new SandboxPolicyViolationException(
                "Multi-repository execution requires filesystem, environment and network isolation."
            );
    }

    // Project cấm mạng => backend phải cưỡng chế NetworkIsolation.
    // Không chạy fail-open khi NoSandbox được phép trên môi trường dev.
    private static void RequireNetworkEnforcement(
        AiCliRequest request,
        SandboxSelection selection,
        SandboxPolicy policy,
        Hrm.Application.Abstractions.MultiRepo.RepoInvocation? repository
    )
    {
        if (
            request.Sandbox()?.AllowNetwork == false
            && (
                selection.Backend.IsUnsandboxed
                || !selection.Availability.Capabilities.HasFlag(
                    SandboxCapabilities.NetworkIsolation
                )
            )
        )
        {
            throw new SandboxPolicyViolationException(
                $"Sandbox backend {selection.Backend.Name} cannot enforce project network isolation."
            );
        }
        if (
            repository is not null
            && policy.Network.Mode == SandboxNetworkMode.Allowlist
            && !selection.Availability.Capabilities.HasFlag(SandboxCapabilities.NetworkAllowlist)
        )
            throw new SandboxPolicyViolationException(
                "Multi-repository network allowlist is unsupported."
            );
    }

    private static List<string> PassThroughEnv(AiCliProviderOptions provider, AiCliRequest request)
    {
        var passThrough = provider
            .EnvWhitelist.Where(n =>
                !string.IsNullOrWhiteSpace(n) && SandboxEnvironmentVariables.IsHostLocal(n)
            )
            .ToList();
        if (request.ToolPolicy == AiCliToolPolicy.NoTools)
            passThrough.Clear();
        return passThrough;
    }

    private async Task<AiCliResult> RunInSandboxAsync(
        SandboxSelection selection,
        SandboxSpec spec,
        SandboxCommand command,
        CancellationToken ct
    )
    {
        var sw = Stopwatch.StartNew();
        await using var sandbox = selection.Backend.Create();
        try
        {
            await sandbox.PrepareAsync(spec, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
            when (ex is not OperationCanceledException and not InvalidOperationException)
        {
            throw new SandboxUnavailableException(
                $"Sandbox backend {selection.Backend.Name} could not be prepared: {ex.Message}"
            );
        }

        var result = await sandbox.RunAsync(command, ct).ConfigureAwait(false);
        sw.Stop();

        _logger.LogInformation(
            "Sandbox run {RunId} finished: exit {ExitCode}, timedOut {TimedOut}, oom {Oom}, diskExceeded {Disk}, duration {Duration}",
            spec.RunId,
            result.ExitCode,
            result.TimedOut,
            result.OutOfMemory,
            result.DiskLimitExceeded,
            result.Duration
        );

        return new AiCliResult(
            result.ExitCode,
            _redactor.Redact(result.Stdout),
            _redactor.Redact(AppendNotes(result, spec.Policy)),
            result.TimedOut,
            result.Duration > TimeSpan.Zero ? result.Duration : sw.Elapsed,
            result.Truncated
        );
    }

    /// <summary>
    /// Workspace cho sandbox. WorkDir quá rộng (gốc ổ đĩa, thư mục tạm, gốc workspace, profile người dùng...) KHÔNG được mount:
    /// thay bằng thư mục rỗng riêng của run (ví dụ run triage không cần file nào).
    /// </summary>
    private SandboxWorkspace ResolveWorkspace(
        string workDir,
        SandboxOptions options,
        string runId,
        out string? scratchDir
    )
    {
        scratchDir = null;
        if (!string.IsNullOrWhiteSpace(workDir))
        {
            var full = Path.GetFullPath(workDir);
            if (!Directory.Exists(full))
            {
                throw new InvalidOperationException($"Work directory '{workDir}' does not exist.");
            }

            if (!IsTooBroad(full, options))
            {
                return GitWorktreeLayout.Describe(full);
            }

            _logger.LogInformation(
                "WorkDir {WorkDir} quá rộng để mount vào sandbox; dùng thư mục rỗng riêng cho run {RunId}",
                full,
                runId
            );
        }

        scratchDir = Path.Combine(Path.GetFullPath(options.ScratchRoot), "ws-" + runId);
        Directory.CreateDirectory(scratchDir);
        return new SandboxWorkspace(scratchDir);
    }

    private bool IsTooBroad(string fullPath, SandboxOptions options)
    {
        var root = Path.GetFullPath(_workspaceOptions.Value.RootPath);
        var forbidden = new List<string?>
        {
            root,
            Path.Combine(root, "runs"),
            Path.Combine(root, "repos"),
            Path.GetFullPath(options.ScratchRoot),
            Path.GetTempPath(),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetEnvironmentVariable("HOME"),
        };

        var candidate = TrimSeparator(fullPath);

        // Dưới gốc workspace chỉ git worktree của một run mới được mount; thư mục gộp (runs/, repos/, runs/<namespace>/...,
        // plan 015) không có .git nên bị coi là quá rộng bất kể bố cục.
        var rootPrefix = TrimSeparator(root) + Path.DirectorySeparatorChar;
        if (
            candidate.StartsWith(rootPrefix, PathComparison)
            && !Directory.Exists(Path.Combine(fullPath, ".git"))
            && !File.Exists(Path.Combine(fullPath, ".git"))
        )
        {
            return true;
        }

        if (
            string.Equals(
                candidate,
                TrimSeparator(Path.GetPathRoot(fullPath) ?? string.Empty),
                PathComparison
            )
        )
        {
            return true;
        }

        foreach (var item in forbidden.Where(f => !string.IsNullOrWhiteSpace(f)))
        {
            var target = TrimSeparator(Path.GetFullPath(item!));
            if (
                string.Equals(candidate, target, PathComparison)
                || target.StartsWith(candidate + Path.DirectorySeparatorChar, PathComparison)
            )
            {
                return true;
            }
        }

        return false;
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static string TrimSeparator(string path) =>
        path.Length > 1
            ? path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            : path;

    /// <summary>
    /// Biến môi trường truyền vào sandbox: chỉ API key whitelist của đúng nhà cung cấp (nếu Worker có), cộng env của request/adapter.
    /// Biến "của host" (PATH, APPDATA, HOME...) không đi vào container; backend host tự thêm biến nền qua HostPassThroughEnv.
    /// </summary>
    private IReadOnlyList<SandboxEnvVar> BuildPolicyEnv(
        AiCliProviderOptions provider,
        AiCliRequest request,
        AiCliInvocation invocation,
        bool unsandboxed
    )
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        AddProviderKeys(values, provider, request);
        AddRequestEnv(values, request, invocation, unsandboxed);
        return values
            .Select(kv => new SandboxEnvVar(kv.Key, kv.Value))
            .OrderBy(v => v.Name, StringComparer.Ordinal)
            .ToList();
    }

    private static void AddProviderKeys(
        Dictionary<string, string> values,
        AiCliProviderOptions provider,
        AiCliRequest request
    )
    {
        var names =
            request.ToolPolicy == AiCliToolPolicy.NoTools
                ? ConnectAI.Catalog.ProviderCatalog.KeyEnvForCli(request.Cli)
                : (IEnumerable<string>)(provider.EnvWhitelist ?? new List<string>());
        foreach (var name in names)
        {
            if (string.IsNullOrWhiteSpace(name) || SandboxEnvironmentVariables.IsHostLocal(name))
            {
                continue;
            }

            var value = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrEmpty(value))
            {
                values[name] = value;
            }
        }
    }

    private void AddRequestEnv(
        Dictionary<string, string> values,
        AiCliRequest request,
        AiCliInvocation invocation,
        bool unsandboxed
    )
    {
        foreach (
            var source in request.ToolPolicy == AiCliToolPolicy.NoTools
                ? Array.Empty<IReadOnlyDictionary<string, string>?>()
                : new[] { request.Env, invocation.Env }
        )
        {
            if (source is null)
            {
                continue;
            }

            foreach (var (name, value) in source)
            {
                AddRequestVariable(values, name, value, unsandboxed);
            }
        }
    }

    private void AddRequestVariable(
        Dictionary<string, string> values,
        string name,
        string value,
        bool unsandboxed
    )
    {
        if (
            !SandboxEnvironmentVariables.IsValidName(name)
            || SandboxEnvironmentVariables.IsHostLocal(name)
        )
        {
            if (!unsandboxed)
            {
                _logger.LogWarning(
                    "Bỏ qua biến môi trường '{Name}' của request: tên không hợp lệ hoặc chỉ có nghĩa trên host",
                    name
                );
            }

            return;
        }

        values[name] = value;
    }

    private void WarnUnenforced(SandboxSelection selection, SandboxPolicy policy)
    {
        var caps = selection.Availability.Capabilities;
        var gaps = new List<string>();
        if (!caps.HasFlag(SandboxCapabilities.FilesystemIsolation))
        {
            gaps.Add("cô lập file");
        }

        if (
            policy.Network.Mode == SandboxNetworkMode.None
            && !caps.HasFlag(SandboxCapabilities.NetworkIsolation)
        )
        {
            gaps.Add("chặn mạng");
        }

        if (
            policy.Network.Mode == SandboxNetworkMode.Allowlist
            && !caps.HasFlag(SandboxCapabilities.NetworkAllowlist)
        )
        {
            gaps.Add("allowlist domain");
        }

        if (gaps.Count > 0 && !selection.Backend.IsUnsandboxed)
        {
            _logger.LogWarning(
                "Backend {Backend} không cưỡng chế được: {Gaps} (policy {Profile}). {Limitations}",
                selection.Backend.Name,
                string.Join(", ", gaps),
                policy.Profile,
                selection.Backend.Limitations
            );
        }
    }

    private static string AppendNotes(SandboxRunResult result, SandboxPolicy policy)
    {
        var stderr = result.Stderr;
        if (result.OutOfMemory)
        {
            stderr += $"\n[sandbox] bị diệt vì vượt giới hạn RAM {policy.MemoryMb} MB";
        }

        if (result.DiskLimitExceeded)
        {
            stderr += $"\n[sandbox] bị diệt vì ghi vượt giới hạn đĩa {policy.DiskMb} MB";
        }

        return stderr;
    }

    private void DeleteScratch(string? scratchDir)
    {
        if (scratchDir is null)
        {
            return;
        }

        try
        {
            if (Directory.Exists(scratchDir))
            {
                Directory.Delete(scratchDir, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(
                ex,
                "Không xoá được thư mục scratch {Dir}; reaper sẽ dọn",
                scratchDir
            );
        }
    }

    private static AiCliProviderOptions? FindProvider(AiCliOptions options, string cli)
    {
        if (string.IsNullOrWhiteSpace(cli) || options.Providers is null)
        {
            return null;
        }

        foreach (var (key, value) in options.Providers)
        {
            if (string.Equals(key, cli, StringComparison.OrdinalIgnoreCase))
            {
                return value;
            }
        }

        return null;
    }
}
