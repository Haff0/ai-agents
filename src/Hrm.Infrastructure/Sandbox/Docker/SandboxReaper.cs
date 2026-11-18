using System.Globalization;
using Hrm.Application.Abstractions.Sandbox;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Sandbox.Docker;

public sealed record ReapReport(
    int ContainersRemoved,
    int NetworksRemoved,
    int ScratchRemoved,
    IReadOnlyList<string> Errors
)
{
    public static ReapReport Empty { get; } = new(0, 0, 0, Array.Empty<string>());

    public int Total => ContainersRemoved + NetworksRemoved + ScratchRemoved;
}

/// <summary>
/// Dọn tài nguyên sandbox mồ côi (Worker sập giữa run, dispose lỗi): container/mạng docker mang nhãn <c>hrm.sandbox</c>
/// đã quá hạn (<c>hrm.sandbox.deadline</c> + grace) và thư mục scratch cũ. Chạy lúc khởi động và định kỳ; an toàn khi nhiều
/// Worker cùng chạy vì chỉ dựa vào hạn, không dựa vào chủ sở hữu.
/// </summary>
public sealed class SandboxReaper
{
    private readonly IDockerCli _docker;
    private readonly IOptionsMonitor<SandboxOptions> _options;
    private readonly ILogger<SandboxReaper> _logger;
    private readonly TimeProvider _time;

    public SandboxReaper(
        IDockerCli docker,
        IOptionsMonitor<SandboxOptions> options,
        ILogger<SandboxReaper> logger,
        TimeProvider? timeProvider = null
    )
    {
        _docker = docker;
        _options = options;
        _logger = logger;
        _time = timeProvider ?? TimeProvider.System;
    }

    public async Task<ReapReport> ReapOnceAsync(CancellationToken ct)
    {
        var options = _options.CurrentValue;
        var errors = new List<string>();
        var now = _time.GetUtcNow();
        var reap = new ReapContext(
            now.ToUnixTimeSeconds() - Math.Max(0, options.Reaper.GraceSeconds),
            TimeSpan.FromSeconds(Math.Max(5, options.Docker.ControlCommandTimeoutSeconds)),
            errors
        );

        var containers = await RemoveExpiredAsync(
                new ReapTarget(
                    "container",
                    new[]
                    {
                        "ps",
                        "-a",
                        "--filter",
                        $"label={DockerSandboxLabels.Marker}=1",
                        "--format",
                        ListFormat("{{.ID}}|{{.Names}}|"),
                    },
                    id => new[] { "rm", "--force", "--volumes", id }
                ),
                reap,
                ct
            )
            .ConfigureAwait(false);

        // Mạng chỉ xoá được sau khi container nối vào đã biến mất.
        var networks = await RemoveExpiredAsync(
                new ReapTarget(
                    "network",
                    new[]
                    {
                        "network",
                        "ls",
                        "--filter",
                        $"label={DockerSandboxLabels.Marker}=1",
                        "--format",
                        ListFormat("{{.ID}}|{{.Name}}|"),
                    },
                    id => new[] { "network", "rm", id }
                ),
                reap,
                ct
            )
            .ConfigureAwait(false);

        var scratch = ReapScratch(options, now, errors);

        var report = new ReapReport(containers, networks, scratch, errors);
        if (report.Total > 0)
        {
            _logger.LogWarning(
                "Reaper đã dọn {Containers} container, {Networks} mạng, {Scratch} thư mục scratch mồ côi",
                containers,
                networks,
                scratch
            );
        }

        return report;
    }

    private static string ListFormat(string prefix) =>
        prefix + "{{.Label \"" + DockerSandboxLabels.Deadline + "\"}}";

    /// <summary>Loại tài nguyên cần dọn: lệnh liệt kê và cách dựng lệnh xoá theo id.</summary>
    private sealed record ReapTarget(
        string Kind,
        IReadOnlyList<string> ListArgs,
        Func<string, IReadOnlyList<string>> RemoveArgs
    );

    private sealed record ReapContext(long CutoffUnix, TimeSpan Timeout, List<string> Errors);

    private async Task<int> RemoveExpiredAsync(
        ReapTarget target,
        ReapContext reap,
        CancellationToken ct
    )
    {
        var list = await TryListAsync(target, reap, ct).ConfigureAwait(false);
        if (list is null)
            return 0;

        var removed = 0;
        foreach (
            var line in list.StdOut.Split(
                '\n',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
            )
        )
        {
            if (ExpiredEntry(line, reap.CutoffUnix) is not { } entry)
                continue;
            if (await RemoveOneAsync(target, reap, entry, ct).ConfigureAwait(false))
                removed++;
        }

        return removed;
    }

    private async Task<DockerCliResult?> TryListAsync(
        ReapTarget target,
        ReapContext reap,
        CancellationToken ct
    )
    {
        var kind = target.Kind;
        DockerCliResult list;
        try
        {
            list = await _docker.RunAsync(target.ListArgs, ct, reap.Timeout).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            reap.Errors.Add($"{kind}: {ex.Message}");
            return null;
        }

        if (!list.Ok)
        {
            // Không có docker/daemon tắt là chuyện bình thường với backend khác: chỉ ghi nhận.
            reap.Errors.Add($"{kind}: docker không phản hồi ({list.Summary})");
            _logger.LogDebug("Reaper bỏ qua {Kind}: {Detail}", kind, list.Summary);
            return null;
        }
        return list;
    }

    /// <summary>Id và tên của dòng liệt kê đã quá hạn; null nếu thiếu nhãn hạn (không phải của ta hoặc bản cũ) hoặc chưa hết hạn.</summary>
    private static (string Id, string Name)? ExpiredEntry(string line, long cutoffUnix)
    {
        var parts = line.Split('|');
        if (
            parts.Length < 3
            || !long.TryParse(
                parts[2],
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var deadline
            )
        )
        {
            return null;
        }

        return deadline > cutoffUnix ? null : (parts[0], parts[1]);
    }

    private async Task<bool> RemoveOneAsync(
        ReapTarget target,
        ReapContext reap,
        (string Id, string Name) entry,
        CancellationToken ct
    )
    {
        var result = await _docker
            .RunAsync(target.RemoveArgs(entry.Id), ct, reap.Timeout)
            .ConfigureAwait(false);
        if (result.Ok)
        {
            _logger.LogInformation(
                "Reaper đã xoá {Kind} mồ côi {Name} ({Id})",
                target.Kind,
                entry.Name,
                entry.Id
            );
            return true;
        }

        reap.Errors.Add($"{target.Kind} {entry.Name}: {result.Summary}");
        return false;
    }

    private int ReapScratch(SandboxOptions options, DateTimeOffset now, List<string> errors)
    {
        var root = options.ScratchRoot;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            return 0;
        }

        var maxAge = TimeSpan.FromMinutes(Math.Max(1, options.Reaper.ScratchMaxAgeMinutes));
        var removed = 0;
        foreach (var dir in Directory.EnumerateDirectories(root))
        {
            try
            {
                var age = now.UtcDateTime - Directory.GetLastWriteTimeUtc(dir);
                if (age > maxAge)
                {
                    Directory.Delete(dir, recursive: true);
                    removed++;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errors.Add($"scratch {dir}: {ex.Message}");
            }
        }

        return removed;
    }
}
