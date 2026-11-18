using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using Hrm.Cli.Output;
using Hrm.Contracts.WorkRequests;

namespace Hrm.Cli.Commands;

internal static class PreviewCommand
{
    /// <summary>Tuỳ chọn của lệnh <c>preview</c>, để phần xử lý đọc lại từ kết quả phân tích dòng lệnh.</summary>
    private sealed record Inputs(Option<string?> File, Option<bool> Run, Option<bool> Yes);

    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    public static Command Create(CliHost host)
    {
        var command = new Command(
            "preview",
            "Preview routing, plan and cost without executing a coding task."
        );
        var file = new Option<string?>("--file")
        {
            Description = "Request JSON file; '-' reads JSON from stdin.",
        };
        var run = new Option<bool>("--run")
        {
            Description = "Submit the same request with previewId after confirmation.",
        };
        var yes = new Option<bool>("--yes")
        {
            Description = "Explicitly confirm --run without prompting.",
        };
        command.Options.Add(file);
        command.Options.Add(run);
        command.Options.Add(yes);
        var inputs = new Inputs(file, run, yes);
        command.SetAction((parse, ct) => RunAsync(host, inputs, parse, ct));
        return command;
    }

    private static async Task<int> RunAsync(
        CliHost host,
        Inputs inputs,
        ParseResult parse,
        CancellationToken ct
    )
    {
        var path = parse.GetValue(inputs.File);
        var execute = parse.GetValue(inputs.Run);
        var confirmed = parse.GetValue(inputs.Yes);
        if (string.IsNullOrWhiteSpace(path))
            return host.UsageError("--file is required.");
        if (confirmed && !execute)
            return host.UsageError("--yes requires --run.");
        if (execute && !confirmed && (path == "-" || parse.GetValue(host.Json)))
            return host.UsageError("--run with stdin or --json requires explicit --yes.");
        var (json, readExit) = await ReadRequestJsonAsync(host, path, ct);
        if (readExit is { } readFailed)
            return readFailed;
        var (body, bodyExit) = ParseBody(host, json!);
        if (bodyExit is { } bodyFailed)
            return bodyFailed;
        if (!host.TryOpen(parse, out var session, out var exit))
            return exit;
        var response = await session.Client.PreviewAsync(body! with { PreviewId = null }, ct);
        if (response.Error is { } error)
            return host.Fail(error);
        var preview = response.Value!;
        if (!session.Json)
            Print(host.Out, preview);
        if (!execute)
        {
            if (session.Json)
                await host.Out.WriteLineAsync(JsonSerializer.Serialize(preview, WebJson));
            return ExitCodes.Ok;
        }
        if (!confirmed)
            confirmed = string.Equals(
                host.Rt.ReadSecret("Submit this preview for real execution? [y/N] "),
                "y",
                StringComparison.OrdinalIgnoreCase
            );
        if (!confirmed)
        {
            await host.Err.WriteLineAsync("Not submitted.");
            return ExitCodes.Ok;
        }
        return await SubmitPreviewAsync(host, session, new(body!, preview), ct);
    }

    /// <summary>Đọc JSON yêu cầu từ stdin hoặc file (tối đa 64 KiB); trả mã thoát nếu không đọc được hoặc quá lớn.</summary>
    private static async Task<(string? Json, int? Exit)> ReadRequestJsonAsync(
        CliHost host,
        string path,
        CancellationToken ct
    )
    {
        string json;
        try
        {
            if (path == "-")
                json = host.Rt.ReadStdin() ?? "";
            else
            {
                await using var stream = File.OpenRead(path);
                if (stream.Length > 65536)
                    return (null, host.UsageError("request JSON exceeds 64 KiB."));
                using var reader = new StreamReader(stream);
                json = await reader.ReadToEndAsync(ct);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (null, host.UsageError("cannot read request file."));
        }
        return json.Length > 65536
            ? (null, host.UsageError("request JSON exceeds 64 KiB."))
            : (json, null);
    }

    /// <summary>Giải mã và kiểm tra yêu cầu preview: có tiêu đề/mô tả đúng độ dài và chưa gắn previewId.</summary>
    private static (CreateWorkRequestBody? Body, int? Exit) ParseBody(CliHost host, string json)
    {
        CreateWorkRequestBody? body;
        try
        {
            body = JsonSerializer.Deserialize<CreateWorkRequestBody>(json, WebJson);
        }
        catch (JsonException)
        {
            return (
                null,
                host.UsageError("request file must contain a valid JSON request object.")
            );
        }
        if (
            body == null
            || string.IsNullOrWhiteSpace(body.Title)
            || body.Title.Length > 200
            || string.IsNullOrWhiteSpace(body.Description)
            || body.Description.Length > 20000
            || body.PreviewId != null
        )
            return (
                null,
                host.UsageError(
                    "request must include title (1–200) and description (1–20000), without previewId."
                )
            );
        return (body, null);
    }

    /// <summary>Gửi chính yêu cầu đó với previewId đã xác nhận (idempotent theo id preview) và in kết quả.</summary>
    /// <summary>Yêu cầu gốc cùng kết quả preview đã xác nhận.</summary>
    private sealed record PreviewSubmission(CreateWorkRequestBody Body, PlanPreviewResult Preview);

    private static async Task<int> SubmitPreviewAsync(
        CliHost host,
        Session session,
        PreviewSubmission submission,
        CancellationToken ct
    )
    {
        var (body, preview) = submission;
        var result = await session.Client.CreateAsync(
            body with
            {
                DryRun = false,
                PreviewId = preview.Id,
                ProjectId = preview.ProjectId,
            },
            "preview-" + preview.Id.ToString("N"),
            ct
        );
        if (result.Error is { } failure)
            return host.Fail(failure);
        await host.Out.WriteLineAsync(
            session.Json
                ? JsonSerializer.Serialize(
                    new { preview, workRequestId = result.Value!.Id },
                    WebJson
                )
                : "Submitted " + result.Value!.Id
        );
        return ExitCodes.Ok;
    }

    private static void Print(TextWriter output, PlanPreviewResult p)
    {
        output.WriteLine(
            $"Preview {p.Id}; expires {p.ExpiresUtc:u}; mode {TextFormat.OneLine(p.ExecutionMode, 40)}"
        );
        var rows = p
            .Packages.Select(x =>
                (IReadOnlyList<string>)
                    new[]
                    {
                        TextFormat.OneLine(x.Id, 40),
                        TextFormat.OneLine(string.Join(",", x.DependsOn), 60),
                        TextFormat.OneLine(x.Routing?.Tier, 10),
                        TextFormat.OneLine(x.Routing?.Cli, 30),
                        TextFormat.OneLine(x.Routing?.Model, 60),
                        $"{x.EstimatedCostMin.ToString("0.######", CultureInfo.InvariantCulture)}..{x.EstimatedCostMax.ToString("0.######", CultureInfo.InvariantCulture)}",
                        TextFormat.OneLine(string.Join(",", x.FilesScope), 80),
                    }
            )
            .ToList();
        output.Write(
            TableWriter.Render(
                new[]
                {
                    "Package",
                    "Depends on",
                    "Tier",
                    "CLI",
                    "Model",
                    "USD estimate",
                    "Proposed scope",
                },
                rows
            )
        );
        output.WriteLine(
            FormattableString.Invariant(
                $"Total USD {p.EstimatedCostMin:0.######}..{p.EstimatedCostMax:0.######}; estimated {p.EstimatedMinutesMin}..{p.EstimatedMinutesMax} minutes (not queue time)."
            )
        );
        output.WriteLine(TextFormat.Sanitize(p.Plan));
        foreach (var warning in p.Warnings)
            output.WriteLine("Warning: " + TextFormat.OneLine(warning, 500));
    }
}
