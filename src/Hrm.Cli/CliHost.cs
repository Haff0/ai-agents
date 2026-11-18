using System.CommandLine;
using System.Text.Json;
using Hrm.Cli.Client;
using Hrm.Cli.Commands;
using Hrm.Cli.Config;
using Hrm.Cli.Output;
using Hrm.Contracts.WorkRequests;

namespace Hrm.Cli;

/// <summary>Kết nối đã giải quyết cấu hình: client sẵn sàng gọi API.</summary>
internal sealed class Session
{
    public Session(AitaskClient client, Uri baseUri, ResolvedSettings settings, bool json)
    {
        Client = client;
        BaseUri = baseUri;
        Settings = settings;
        Json = json;
    }

    public AitaskClient Client { get; }
    public Uri BaseUri { get; }
    public ResolvedSettings Settings { get; }
    public bool Json { get; }
}

/// <summary>
/// Ngữ cảnh dùng chung của các lệnh: tuỳ chọn toàn cục (<c>--url --api-key --json</c>), mở kết nối từ cấu hình,
/// in lỗi API và chờ request kết thúc.
/// </summary>
internal sealed class CliHost
{
    public CliHost(CliRuntime runtime)
    {
        Rt = runtime;
        Url = new Option<string?>("--url")
        {
            HelpName = "url",
            Description = "API base URL (default: $AITASK_URL, then ~/.aitask/config.json).",
            Recursive = true,
        };
        ApiKey = new Option<string?>("--api-key")
        {
            HelpName = "key",
            Description =
                "API key. Visible in shell history and process lists; prefer 'aitask login' or $AITASK_API_KEY.",
            Recursive = true,
        };
        Json = new Option<bool>("--json")
        {
            Description = "Machine-readable JSON output instead of text.",
            Recursive = true,
        };
    }

    public CliRuntime Rt { get; }
    public Option<string?> Url { get; }
    public Option<string?> ApiKey { get; }
    public Option<bool> Json { get; }

    public TextWriter Out => Rt.Out;
    public TextWriter Err => Rt.Err;

    /// <summary>Đọc cấu hình (option &gt; env &gt; file) và dựng client. Lỗi cấu hình được in ra và trả về mã thoát.</summary>
    public bool TryOpen(ParseResult parse, out Session session, out int exitCode)
    {
        session = null!;
        exitCode = ExitCodes.Ok;

        StoredConfig file;
        try
        {
            file = Rt.ConfigStore.Load();
        }
        catch (ConfigException ex)
        {
            Err.WriteLine($"error: {ex.Message}");
            exitCode = ExitCodes.Error;
            return false;
        }

        var apiKeyOption = parse.GetValue(ApiKey);
        var settings = SettingsResolver.Resolve(parse.GetValue(Url), apiKeyOption, Rt.Env, file);
        if (settings.ApiKey.Source == "option")
            Err.WriteLine(
                "warning: --api-key is visible in shell history and process lists; prefer 'aitask login' or AITASK_API_KEY."
            );

        if (!settings.Url.HasValue)
        {
            exitCode = UsageError(
                "API url is not configured: pass --url, set AITASK_URL, or run 'aitask login --url <url>'."
            );
            return false;
        }

        if (!SettingsResolver.TryParseUrl(settings.Url.Value, out var baseUri, out var urlError))
        {
            exitCode = UsageError(urlError);
            return false;
        }

        if (settings.ApiKey.HasValue && SettingsResolver.IsInsecureRemote(baseUri))
            Err.WriteLine(
                $"warning: sending the API key over plain http to {baseUri.Host}; use https to protect it."
            );
        if (
            settings.ApiKey.Source == "file"
            && Rt.ConfigStore.PermissionWarning() is { } permission
        )
            Err.WriteLine($"warning: {permission}");

        var client = new AitaskClient(Rt.Http, baseUri, settings.ApiKey.Value)
        {
            SseIdleTimeout = Rt.Options.SseIdleTimeout,
        };
        session = new Session(client, baseUri, settings, parse.GetValue(Json));
        return true;
    }

    /// <summary>In lỗi API ra stderr và trả mã thoát tương ứng.</summary>
    public int Fail(ApiError error)
    {
        Err.WriteLine($"error: {TextFormat.Sanitize(error.Message)}");
        return ExitCodes.ForError(error);
    }

    public int GeneralError(string message)
    {
        Err.WriteLine($"error: {message}");
        return ExitCodes.Error;
    }

    public int UsageError(string message)
    {
        Err.WriteLine($"error: {message}");
        Err.WriteLine("Run 'aitask --help' for usage.");
        return ExitCodes.Usage;
    }

    /// <summary>
    /// Theo dõi <paramref name="id"/> đến khi kết thúc (SSE có kết nối lại, hoặc polling nếu <paramref name="wait"/> chỉ định),
    /// rồi in kết quả. Tiến trình ra stderr nên stdout chỉ chứa kết quả.
    /// </summary>
    public async Task<int> WaitAndReportAsync(
        Session session,
        Guid id,
        WaitOptions wait,
        ParseResult parse,
        string? outFile,
        CancellationToken ct,
        Func<WorkRequestState, int>? exitFor = null
    )
    {
        var timeout = wait.TimeoutOf(parse);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (timeout is { } limit)
            linked.CancelAfter(limit);

        var watch = Rt.Options.Watch with { PollInterval = wait.PollInterval(parse) };
        var watcher = new StatusWatcher(session.Client, Rt.Delay, watch)
        {
            OnChange = (ev, _) =>
            {
                if (!session.Json)
                    Err.WriteLine($"status: {ev.Status}");
            },
            OnNotice = message => Err.WriteLine(message),
        };

        WatchOutcome outcome;
        try
        {
            outcome = await watcher.RunAsync(id, linked.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Err.WriteLine(
                $"error: timed out after {timeout?.TotalSeconds:0.#}s waiting for {id} (last status: {watcher.LastStatus?.ToString() ?? "unknown"})."
            );
            return ExitCodes.Error;
        }

        return outcome.Error is { } error
            ? Fail(error)
            : await ReportResultAsync(session, id, outFile, ct, exitFor);
    }

    /// <summary>
    /// Lấy chi tiết request, in (bảng hoặc JSON), lưu result.json nếu có <paramref name="outFile"/>.
    /// Mã thoát theo trạng thái (<see cref="ExitCodes.ForState"/>) trừ khi <paramref name="exitFor"/> chỉ định khác.
    /// </summary>
    public async Task<int> ReportResultAsync(
        Session session,
        Guid id,
        string? outFile,
        CancellationToken ct,
        Func<WorkRequestState, int>? exitFor = null
    )
    {
        var result = await session.Client.GetAsync(id, ct);
        if (result.Error is { } error)
            return Fail(error);
        var detail = result.Value!;

        if (session.Json)
            await Out.WriteLineAsync(result.Raw);
        else
            await Out.WriteAsync(ResultView.Render(detail));

        var exit = (exitFor ?? ExitCodes.ForState)(detail.Status);
        if (!detail.Status.IsTerminal())
            Err.WriteLine(
                $"note: request is still {detail.Status}; use 'aitask watch {id}' to follow it."
            );

        if (outFile is not null && SaveResultJson(detail, outFile) is { } saveError)
        {
            Err.WriteLine($"error: {saveError}");
            return ExitCodes.Error;
        }

        return exit;
    }

    private string? SaveResultJson(WorkRequestDetail detail, string path)
    {
        if (ResultView.PickRun(detail) is not { } run)
            return $"no result.json is available for this request yet (status {detail.Status}); nothing written to '{path}'.";

        var text = run.ResultJson!;
        try
        {
            using var doc = JsonDocument.Parse(text);
            text = JsonSerializer.Serialize(
                doc.RootElement,
                new JsonSerializerOptions { WriteIndented = true }
            );
        }
        catch (JsonException)
        {
            // Giữ nguyên văn bản gốc nếu AI trả JSON hỏng; người dùng vẫn cần xem được.
        }

        try
        {
            File.WriteAllText(path, text + Environment.NewLine);
            Err.WriteLine($"saved result.json of run {run.Id} to {path}");
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"cannot write '{path}': {ex.Message}";
        }
    }
}
