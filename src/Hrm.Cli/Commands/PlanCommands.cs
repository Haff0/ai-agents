using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using Hrm.Contracts.WorkRequests;

namespace Hrm.Cli.Commands;

/// <summary>
/// <c>aitask plan ...</c> (plan 055): tạo PlanRun từ plan, xem/sửa DAG, duyệt, điều khiển và theo dõi tiến độ.
/// Worker bắt đầu chạy ngay khi PlanRun được duyệt; <c>run</c> chỉ theo dõi đến khi kết thúc.
/// </summary>
internal static class PlanCommands
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
    };

    public static Command Create(CliHost host)
    {
        var command = new Command("plan", "Run a whole plan as a reviewed DAG of work packages.");
        var project = new Option<Guid>("--project")
        {
            Description = "Project id the plan run belongs to.",
            Required = true,
            Recursive = true,
        };
        command.Options.Add(project);

        command.Subcommands.Add(CreateRun(host, project));
        command.Subcommands.Add(Show(host, project));
        command.Subcommands.Add(
            Decide(host, project, "approve", "Approve the exact DAG snapshot (needs --hash).")
        );
        command.Subcommands.Add(
            Decide(host, project, "reject", "Reject the DAG snapshot (needs --hash).")
        );
        command.Subcommands.Add(Simple(host, project, "pause", "Pause a running plan run."));
        command.Subcommands.Add(Simple(host, project, "resume", "Resume a paused plan run."));
        command.Subcommands.Add(Simple(host, project, "cancel", "Cancel a plan run."));
        command.Subcommands.Add(
            Simple(host, project, "replan", "Propose a revised DAG for blocked packages.")
        );
        command.Subcommands.Add(
            PackageAction(host, project, "retry", "Retry a failed or blocked package.")
        );
        command.Subcommands.Add(
            PackageAction(host, project, "skip", "Skip a package nothing depends on.")
        );
        command.Subcommands.Add(
            Events(
                host,
                project,
                "events",
                "Print the progress events of a plan run.",
                follow: false
            )
        );
        command.Subcommands.Add(
            Events(
                host,
                project,
                "run",
                "Follow a plan run until it ends; exit code reflects the outcome.",
                follow: true
            )
        );
        command.Subcommands.Add(Export(host, project));
        command.Subcommands.Add(Import(host, project));
        return command;
    }

    private static Argument<Guid> IdArgument() =>
        new("id") { Description = "Plan run id printed by 'aitask plan create'." };

    private static Command CreateRun(CliHost host, Option<Guid> project)
    {
        var command = new Command("create", "Create a plan run in Draft with a proposed DAG.");
        var source = new Option<string>("--source")
        {
            Description =
                "repo (a plan file in the project repository) or content (--content-file).",
            DefaultValueFactory = _ => "repo",
        };
        var path = new Option<string?>("--plan-path")
        {
            Description = "documentation/plans/<group>/NNN-name/NNN-name.md (repo source; group = done-verified|done-unverified|not-done).",
        };
        var gitRef = new Option<string?>("--ref")
        {
            Description = "Branch or commit (default: project default branch).",
        };
        var planId = new Option<string?>("--plan-id") { Description = "Plan id (content source)." };
        var contentFile = new Option<string?>("--content-file")
        {
            Description = "Plan markdown file (content source).",
        };
        var budget = new Option<decimal>("--budget")
        {
            Description = "Hard USD budget for the whole run.",
            Required = true,
        };
        var maxRuns = new Option<int>("--max-runs")
        {
            Description = "Maximum CLI runs for the whole run.",
            Required = true,
        };
        var allow = new Option<bool>("--allow-unapproved")
        {
            Description = "Accept a draft/done plan.",
        };
        var refine = new Option<bool>("--refine")
        {
            Description = "Ask the optional LLM refinement step.",
        };
        var repo = new Option<string[]>("--repo")
        {
            Description =
                "Extra repository as alias=url (repeatable); must be allowed for the project.",
            AllowMultipleArgumentsPerToken = false,
        };
        foreach (
            var o in new Option[]
            {
                source,
                path,
                gitRef,
                planId,
                contentFile,
                budget,
                maxRuns,
                allow,
                refine,
                repo,
            }
        )
            command.Options.Add(o);

        command.SetAction(
            async (parse, ct) =>
            {
                string? content = null;
                if (parse.GetValue(contentFile) is { } file)
                {
                    try
                    {
                        content = await File.ReadAllTextAsync(file, ct);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        return host.UsageError("cannot read the plan file.");
                    }
                }

                var repos = new List<PlanRepoDto>();
                foreach (var pair in parse.GetValue(repo) ?? [])
                {
                    var at = pair.IndexOf('=');
                    if (at <= 0 || at == pair.Length - 1)
                        return host.UsageError("--repo must look like alias=url.");
                    repos.Add(new PlanRepoDto(pair[..at], pair[(at + 1)..]));
                }

                if (!host.TryOpen(parse, out var session, out var exit))
                    return exit;
                var result = await session.Client.CreatePlanRunAsync(
                    parse.GetValue(project),
                    new CreatePlanRunRequest(
                        parse.GetValue(source)!,
                        parse.GetValue(budget),
                        parse.GetValue(maxRuns),
                        parse.GetValue(path),
                        parse.GetValue(gitRef),
                        parse.GetValue(planId),
                        content,
                        null,
                        parse.GetValue(allow),
                        parse.GetValue(refine),
                        repos.Count == 0 ? null : repos
                    ),
                    ct
                );
                return await PrintDetail(host, session, result);
            }
        );
        return command;
    }

    private static Command Show(CliHost host, Option<Guid> project)
    {
        var command = new Command(
            "show",
            "Show a plan run, its DAG, issues, estimate and package states."
        );
        var id = IdArgument();
        var version = new Option<int?>("--dag-version")
        {
            Description = "Show an older DAG version.",
        };
        command.Arguments.Add(id);
        command.Options.Add(version);
        command.SetAction(
            async (parse, ct) =>
            {
                if (!host.TryOpen(parse, out var session, out var exit))
                    return exit;
                return await PrintDetail(
                    host,
                    session,
                    await session.Client.GetPlanRunAsync(
                        parse.GetValue(project),
                        parse.GetValue(id),
                        parse.GetValue(version),
                        ct
                    )
                );
            }
        );
        return command;
    }

    private static Command Decide(
        CliHost host,
        Option<Guid> project,
        string action,
        string description
    )
    {
        var command = new Command(action, description);
        var id = IdArgument();
        var hash = new Option<string>("--hash")
        {
            Description = "DAG hash printed by 'plan show'.",
            Required = true,
        };
        var reason = new Option<string?>("--reason") { Description = "Optional reason." };
        command.Arguments.Add(id);
        command.Options.Add(hash);
        command.Options.Add(reason);
        command.SetAction(
            async (parse, ct) =>
            {
                if (!host.TryOpen(parse, out var session, out var exit))
                    return exit;
                return await PrintDetail(
                    host,
                    session,
                    await session.Client.PlanRunActionAsync(
                        parse.GetValue(project),
                        parse.GetValue(id),
                        action,
                        new PlanRunDecisionRequest(parse.GetValue(hash)!, parse.GetValue(reason)),
                        ct
                    )
                );
            }
        );
        return command;
    }

    private static Command Simple(
        CliHost host,
        Option<Guid> project,
        string action,
        string description
    )
    {
        var command = new Command(action, description);
        var id = IdArgument();
        command.Arguments.Add(id);
        command.SetAction(
            async (parse, ct) =>
            {
                if (!host.TryOpen(parse, out var session, out var exit))
                    return exit;
                return await PrintDetail(
                    host,
                    session,
                    await session.Client.PlanRunActionAsync(
                        parse.GetValue(project),
                        parse.GetValue(id),
                        action,
                        null,
                        ct
                    )
                );
            }
        );
        return command;
    }

    private static Command PackageAction(
        CliHost host,
        Option<Guid> project,
        string action,
        string description
    )
    {
        var command = new Command(action, description);
        var id = IdArgument();
        var package = new Argument<string>("package") { Description = "Package id, e.g. 055-03." };
        command.Arguments.Add(id);
        command.Arguments.Add(package);
        command.SetAction(
            async (parse, ct) =>
            {
                if (!host.TryOpen(parse, out var session, out var exit))
                    return exit;
                return await PrintDetail(
                    host,
                    session,
                    await session.Client.PlanRunActionAsync(
                        parse.GetValue(project),
                        parse.GetValue(id),
                        $"packages/{Uri.EscapeDataString(parse.GetValue(package)!)}/{action}",
                        null,
                        ct
                    )
                );
            }
        );
        return command;
    }

    private static Command Events(
        CliHost host,
        Option<Guid> project,
        string name,
        string description,
        bool follow
    )
    {
        var command = new Command(name, description);
        var id = IdArgument();
        var after = new Option<long>("--after")
        {
            Description = "Only events after this sequence number.",
            DefaultValueFactory = _ => 0L,
        };
        command.Arguments.Add(id);
        command.Options.Add(after);
        command.SetAction(
            async (parse, ct) =>
            {
                if (!host.TryOpen(parse, out var session, out var exit))
                    return exit;
                var error = await session.Client.StreamPlanRunEventsAsync(
                    parse.GetValue(project),
                    parse.GetValue(id),
                    parse.GetValue(after),
                    (sequence, kind, data) =>
                    {
                        host.Out.WriteLine(
                            session.Json
                                ? data.ReplaceLineEndings(" ")
                                : $"#{sequence} {Output.TextFormat.Sanitize(kind)}"
                        );
                        return true;
                    },
                    ct
                );
                if (error is not null)
                    return host.Fail(error);
                if (!follow)
                    return ExitCodes.Ok;

                var final = await session.Client.GetPlanRunAsync(
                    parse.GetValue(project),
                    parse.GetValue(id),
                    null,
                    ct
                );
                if (final.Error is { } failure)
                    return host.Fail(failure);
                return ExitFor(final.Value!.Run.State);
            }
        );
        return command;
    }

    private static Command Export(CliHost host, Option<Guid> project)
    {
        var command = new Command(
            "export",
            "Write the DAG packages as director/work-packages files."
        );
        var id = IdArgument();
        var dir = new Option<string>("--out")
        {
            Description = "Output directory.",
            Required = true,
        };
        var version = new Option<int?>("--dag-version")
        {
            Description = "Export an older DAG version.",
        };
        command.Arguments.Add(id);
        command.Options.Add(dir);
        command.Options.Add(version);
        command.SetAction(
            async (parse, ct) =>
            {
                if (!host.TryOpen(parse, out var session, out var exit))
                    return exit;
                var result = await session.Client.ExportPlanPackagesAsync(
                    parse.GetValue(project),
                    parse.GetValue(id),
                    parse.GetValue(version),
                    ct
                );
                if (result.Error is { } error)
                    return host.Fail(error);
                var target = Path.GetFullPath(parse.GetValue(dir)!);
                Directory.CreateDirectory(target);
                foreach (var file in result.Value!)
                {
                    // Tên tệp do server trả về: chỉ nhận tên trần, không bao giờ ghi ra ngoài thư mục đích.
                    var name = Path.GetFileName(file.Name);
                    if (name != file.Name || !name.EndsWith(".md", StringComparison.Ordinal))
                        return host.Fail(
                            new Client.ApiError(
                                Client.ApiErrorKind.Unexpected,
                                "the server returned an unsafe file name."
                            )
                        );
                    await File.WriteAllTextAsync(Path.Combine(target, name), file.Content, ct);
                }
                await host.Out.WriteLineAsync(
                    session.Json
                        ? JsonSerializer.Serialize(
                            new { files = result.Value!.Count, directory = target },
                            Web
                        )
                        : $"Wrote {result.Value!.Count} package file(s) to {target}"
                );
                return ExitCodes.Ok;
            }
        );
        return command;
    }

    private static Command Import(CliHost host, Option<Guid> project)
    {
        var command = new Command(
            "import",
            "Replace the DAG with packages read from files (creates a new DAG version)."
        );
        var id = IdArgument();
        var dir = new Option<string>("--from")
        {
            Description = "Directory with package .md files.",
            Required = true,
        };
        var expected = new Option<int>("--expected-version")
        {
            Description = "DAG version you edited (see 'plan show').",
            Required = true,
        };
        command.Arguments.Add(id);
        command.Options.Add(dir);
        command.Options.Add(expected);
        command.SetAction(
            async (parse, ct) =>
            {
                var directory = parse.GetValue(dir)!;
                if (!Directory.Exists(directory))
                    return host.UsageError("the --from directory does not exist.");
                var files = new List<PlanPackageFileDto>();
                foreach (
                    var file in Directory
                        .EnumerateFiles(directory, "*.md")
                        .OrderBy(f => f, StringComparer.Ordinal)
                )
                {
                    var name = Path.GetFileName(file);
                    if (
                        name.StartsWith('_')
                        || name.Equals("README.md", StringComparison.OrdinalIgnoreCase)
                    )
                        continue;
                    files.Add(new PlanPackageFileDto(name, await File.ReadAllTextAsync(file, ct)));
                }
                if (files.Count == 0)
                    return host.UsageError("no package files found.");

                if (!host.TryOpen(parse, out var session, out var exit))
                    return exit;
                return await PrintDetail(
                    host,
                    session,
                    await session.Client.ImportPlanPackagesAsync(
                        parse.GetValue(project),
                        parse.GetValue(id),
                        new ImportPlanPackagesRequest(parse.GetValue(expected), files),
                        ct
                    )
                );
            }
        );
        return command;
    }

    internal static int ExitFor(string state) =>
        state switch
        {
            "Completed" => ExitCodes.Ok,
            "Failed" => ExitCodes.Failed,
            "Cancelled" => ExitCodes.Cancelled,
            _ => ExitCodes.Error, // chưa kết thúc (đang chạy, tạm dừng, chờ duyệt)
        };

    private static async Task<int> PrintDetail(
        CliHost host,
        Session session,
        Client.ApiResult<PlanRunDetailDto> result
    )
    {
        if (result.Error is { } error)
            return host.Fail(error);
        if (session.Json)
        {
            await host.Out.WriteLineAsync(result.Raw);
            return ExitCodes.Ok;
        }

        var d = result.Value!;
        var r = d.Run;
        await host.Out.WriteLineAsync(
            $"Plan run {r.Id}  plan {Output.TextFormat.OneLine(r.PlanId, 64)}  state {r.State}"
        );
        await host.Out.WriteLineAsync($"DAG v{d.Dag.Version} ({d.Dag.Origin})  hash {d.Dag.Hash}");
        await host.Out.WriteLineAsync(
            $"Budget {r.CostUsd.ToString("0.####", CultureInfo.InvariantCulture)}/{r.BudgetUsd.ToString("0.####", CultureInfo.InvariantCulture)} USD, max {r.MaxRuns} runs"
        );
        if (r.PauseReason is not null)
            await host.Out.WriteLineAsync(
                $"Reason: {Output.TextFormat.OneLine(r.PauseReason, 120)}"
            );
        if (r.PullRequestUrl is not null)
            await host.Out.WriteLineAsync($"Pull request: {r.PullRequestUrl}");
        if (d.Dag.Estimate is { } e)
            await host.Out.WriteLineAsync(
                $"Estimate ({e.Label}): {e.CostMin.ToString("0.####", CultureInfo.InvariantCulture)}..{e.CostMax.ToString("0.####", CultureInfo.InvariantCulture)} USD, ~{e.MinutesWallMax} min, {e.ExpectedRuns} runs"
            );
        var states = d.Packages.ToDictionary(p => p.PackageId, p => p.State);
        foreach (var p in d.Dag.Packages)
            await host.Out.WriteLineAsync(
                $"  {Output.TextFormat.OneLine(p.Id, 40)}  {states.GetValueOrDefault(p.Id, "-"), -10} {p.Tier ?? "-", -3} after [{string.Join(",", p.DependsOn)}]  {Output.TextFormat.OneLine(p.Title, 60)}"
            );
        foreach (var i in d.Dag.Issues.Where(i => i.Severity == "Error").Take(10))
            await host.Out.WriteLineAsync(
                $"  ERROR {i.Code}: {Output.TextFormat.OneLine(i.Message, 160)}"
            );
        return ExitCodes.Ok;
    }
}
