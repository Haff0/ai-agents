using System.CommandLine;
using System.Text.Json;
using Hrm.Contracts.WorkRequests;

namespace Hrm.Cli.Commands;

internal static class SubmitCommand
{
    private const int MaxTitleChars = 200;
    private const int MaxPromptChars = 20000;

    /// <summary>Đối số và tuỳ chọn của lệnh <c>submit</c>, để phần xử lý đọc lại từ kết quả phân tích dòng lệnh.</summary>
    private sealed record Inputs(
        Argument<string> Prompt,
        Option<string?> Title,
        Option<string?> Repo,
        Option<string?> Branch,
        Option<string?> Repos,
        Option<string[]> Integration,
        Option<string?> Mode,
        Option<string?> IdempotencyKey,
        Option<string?> OutFile,
        WaitOptions Wait
    );

    public static Command Create(CliHost host)
    {
        var command = new Command("submit", "Submit a request to the AI workers and print its id.");
        var inputs = AddInputs(command);
        command.SetAction((parse, ct) => RunAsync(host, inputs, parse, ct));
        return command;
    }

    private static Inputs AddInputs(Command command)
    {
        var prompt = new Argument<string>("prompt")
        {
            Description = "What the AI should do. Use '-' to read the prompt from stdin.",
        };
        var title = new Option<string?>("--title")
        {
            HelpName = "text",
            Description = "Short title (default: first line of the prompt).",
        };
        var repo = new Option<string?>("--repo")
        {
            HelpName = "url",
            Description = "Git repository URL the AI works on.",
        };
        var branch = new Option<string?>("--branch")
        {
            HelpName = "name",
            Description = "Base branch of the repository (default: main).",
        };
        var repos = new Option<string?>("--repos")
        {
            HelpName = "file",
            Description = "JSON array of 1..5 repository targets (replaces --repo/--branch).",
        };
        var integration = new Option<string[]>("--integration-command")
        {
            Description = "Optional integration argv command; repeat for each command.",
        };
        var mode = new Option<string?>("--mode")
        {
            Description =
                "implement (default): the AI may change files; analyze: read-only review.",
        };
        mode.AcceptOnlyFromAmong(WorkRequestModeNames.All.ToArray());
        var idempotencyKey = new Option<string?>("--idempotency-key")
        {
            HelpName = "key",
            Description =
                "Reuse the same key when retrying a failed submit so the request is created at most once.",
        };
        var outFile = new Option<string?>("--out")
        {
            HelpName = "file",
            Description = "With --wait: save the run's result.json to this file.",
        };

        command.Arguments.Add(prompt);
        command.Options.Add(title);
        command.Options.Add(repo);
        command.Options.Add(branch);
        command.Options.Add(mode);
        command.Options.Add(repos);
        command.Options.Add(integration);
        command.Options.Add(idempotencyKey);
        command.Options.Add(outFile);
        var wait = WaitOptions.AddTo(command, defaultTimeoutSeconds: 1800, withWaitFlag: true);
        return new Inputs(
            prompt,
            title,
            repo,
            branch,
            repos,
            integration,
            mode,
            idempotencyKey,
            outFile,
            wait
        );
    }

    private static async Task<int> RunAsync(
        CliHost host,
        Inputs inputs,
        ParseResult parse,
        CancellationToken ct
    )
    {
        if (!host.TryOpen(parse, out var session, out var exit))
            return exit;

        var text = parse.GetValue(inputs.Prompt)!;
        if (text == "-")
            text = host.Rt.ReadStdin() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(text))
            return host.UsageError("the prompt is empty.");
        if (text.Length > MaxPromptChars)
            return host.UsageError(
                $"the prompt is too long ({text.Length} characters; max {MaxPromptChars})."
            );

        var requestTitle = parse.GetValue(inputs.Title) ?? DeriveTitle(text);
        if (requestTitle.Length > MaxTitleChars)
            return host.UsageError($"the title is too long (max {MaxTitleChars} characters).");

        var (targets, targetsExit) = await ReadTargetsAsync(host, inputs, parse, ct);
        if (targetsExit is { } failed)
            return failed;
        var body = new CreateWorkRequestBody(
            requestTitle,
            text,
            parse.GetValue(inputs.Repo),
            parse.GetValue(inputs.Branch),
            parse.GetValue(inputs.Mode),
            Repos: targets,
            IntegrationCommands: parse.GetValue(inputs.Integration)
        );
        var key = parse.GetValue(inputs.IdempotencyKey) ?? Guid.NewGuid().ToString("N");
        var created = await session.Client.CreateAsync(body, key, ct);
        if (created.Error is { } error)
            return host.Fail(error);

        var id = created.Value!.Id;
        if (!inputs.Wait.ShouldWait(parse))
        {
            await host.Out.WriteLineAsync(
                session.Json ? JsonSerializer.Serialize(new { id }) : id.ToString()
            );
            return ExitCodes.Ok;
        }

        host.Err.WriteLine($"submitted {id}");
        return await host.WaitAndReportAsync(
            session,
            id,
            inputs.Wait,
            parse,
            parse.GetValue(inputs.OutFile),
            ct
        );
    }

    /// <summary>Đọc danh sách repository từ file <c>--repos</c> (không dùng chung với --repo/--branch); trả mã thoát nếu sai.</summary>
    private static async Task<(IReadOnlyList<RepoTargetBody>? Targets, int? Exit)> ReadTargetsAsync(
        CliHost host,
        Inputs inputs,
        ParseResult parse,
        CancellationToken ct
    )
    {
        if (parse.GetValue(inputs.Repos) is not { } file)
            return (null, null);
        if (parse.GetValue(inputs.Repo) is not null || parse.GetValue(inputs.Branch) is not null)
            return (null, host.UsageError("--repos cannot be combined with --repo/--branch."));
        try
        {
            if (new FileInfo(file).Length > 32000)
                return (null, host.UsageError("Repository declaration exceeds 32000 bytes."));
            var targets = JsonSerializer.Deserialize<RepoTargetBody[]>(
                await File.ReadAllTextAsync(file, ct),
                new JsonSerializerOptions(JsonSerializerDefaults.Web)
            );
            return targets is { Length: >= 1 and <= 5 }
                ? (targets, null)
                : (null, host.UsageError("Declare 1..5 repositories."));
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return (null, host.UsageError("Cannot read repository declaration JSON."));
        }
    }

    internal static string DeriveTitle(string prompt)
    {
        var line =
            prompt
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .FirstOrDefault()
            ?? "Task";
        return line.Length <= 80 ? line : line[..80];
    }
}
