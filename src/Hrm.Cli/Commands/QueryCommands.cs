using System.CommandLine;
using Hrm.Cli.Output;
using Hrm.Contracts.WorkRequests;

namespace Hrm.Cli.Commands;

/// <summary>Các lệnh chỉ đọc: <c>status</c>, <c>list</c>, <c>result</c>.</summary>
internal static class QueryCommands
{
    public static Command Status(CliHost host)
    {
        var command = new Command("status", "Show the current status of a request.");
        var id = new Argument<Guid>("id")
        {
            Description = "Request id printed by 'aitask submit'.",
        };
        command.Arguments.Add(id);

        command.SetAction(
            async (parse, ct) =>
            {
                if (!host.TryOpen(parse, out var session, out var exit))
                    return exit;

                var result = await session.Client.GetAsync(parse.GetValue(id), ct);
                if (result.Error is { } error)
                    return host.Fail(error);

                if (session.Json)
                    await host.Out.WriteLineAsync(result.Raw);
                else
                    await host.Out.WriteAsync(
                        ResultView.Render(result.Value!, includeResultJson: false)
                    );
                return ExitCodes.Ok;
            }
        );
        return command;
    }

    public static Command Result(CliHost host)
    {
        var command = new Command(
            "result",
            "Show the outcome of a request (summary, runs, files changed, checks). Exit code reflects the final state."
        );
        var id = new Argument<Guid>("id")
        {
            Description = "Request id printed by 'aitask submit'.",
        };
        var outFile = new Option<string?>("--out")
        {
            HelpName = "file",
            Description = "Save the run's result.json to this file.",
        };
        command.Arguments.Add(id);
        command.Options.Add(outFile);

        command.SetAction(
            async (parse, ct) =>
            {
                if (!host.TryOpen(parse, out var session, out var exit))
                    return exit;
                return await host.ReportResultAsync(
                    session,
                    parse.GetValue(id),
                    parse.GetValue(outFile),
                    ct
                );
            }
        );
        return command;
    }

    /// <summary>Tuỳ chọn của lệnh <c>list</c>, để phần xử lý đọc lại từ kết quả phân tích dòng lệnh.</summary>
    private sealed record ListInputs(
        Option<WorkRequestState?> Status,
        Option<int> Skip,
        Option<int> Take,
        Option<string?> Cursor
    );

    /// <summary>Giá trị truy vấn đã đọc từ dòng lệnh.</summary>
    private sealed record ListQuery(WorkRequestState? Status, int Skip, int Take, string? Cursor);

    /// <summary>Một trang danh sách: các dòng, JSON gốc, cursor kế tiếp (v1) hoặc trang offset (alias cũ).</summary>
    private sealed record Listing(
        IReadOnlyList<WorkRequestSummary> Items,
        string? Raw,
        string? NextCursor,
        WorkRequestPage? Legacy
    );

    public static Command List(CliHost host)
    {
        var command = new Command("list", "List requests, newest first.");
        var status = new Option<WorkRequestState?>("--status")
        {
            Description = "Only requests in this state.",
        };
        var skip = new Option<int>("--skip")
        {
            Description = "Deprecated offset paging via the legacy alias; prefer --cursor.",
            DefaultValueFactory = _ => 0,
        };
        var take = new Option<int>("--take")
        {
            Description = "How many requests to show (1-100).",
            DefaultValueFactory = _ => 20,
        };
        take.Aliases.Add("--limit");
        skip.Validators.Add(r =>
        {
            if (r.GetValueOrDefault<int>() < 0)
                r.AddError("--skip must be 0 or greater.");
        });
        take.Validators.Add(r =>
        {
            if (r.GetValueOrDefault<int>() is < 1 or > 100)
                r.AddError("--take must be between 1 and 100.");
        });
        command.Options.Add(status);
        command.Options.Add(skip);
        command.Options.Add(take);
        var cursor = new Option<string?>("--cursor")
        {
            Description = "Opaque nextCursor from the previous v1 page.",
        };
        command.Options.Add(cursor);

        var inputs = new ListInputs(status, skip, take, cursor);
        command.SetAction((parse, ct) => ListAsync(host, inputs, parse, ct));
        return command;
    }

    private static async Task<int> ListAsync(
        CliHost host,
        ListInputs inputs,
        ParseResult parse,
        CancellationToken ct
    )
    {
        if (!host.TryOpen(parse, out var session, out var exit))
            return exit;

        var (listing, fetchExit) = await FetchAsync(
            host,
            session,
            new ListQuery(
                parse.GetValue(inputs.Status),
                parse.GetValue(inputs.Skip),
                parse.GetValue(inputs.Take),
                parse.GetValue(inputs.Cursor)
            ),
            ct
        );
        if (fetchExit is { } fetchFailed)
            return fetchFailed;
        var (items, raw, nextCursor, legacyPage) = listing!;
        if (session.Json)
        {
            await host.Out.WriteLineAsync(raw);
            return ExitCodes.Ok;
        }
        if (items.Count == 0)
        {
            host.Err.WriteLine("no requests found.");
            return ExitCodes.Ok;
        }

        var rows = items
            .Select(i =>
                (IReadOnlyList<string>)
                    new[]
                    {
                        i.Id.ToString(),
                        i.Status.ToString(),
                        TextFormat.Utc(i.UpdatedUtc),
                        TextFormat.OneLine(i.Title, 60),
                    }
            )
            .ToList();
        await host.Out.WriteAsync(
            TableWriter.Render(new[] { "ID", "STATUS", "UPDATED (UTC)", "TITLE" }, rows)
        );

        if (nextCursor is not null)
            host.Err.WriteLine("nextCursor: " + nextCursor + "; use --cursor to continue.");
        if (legacyPage is { } page)
        {
            var shown = page.Skip + page.Items.Count;
            if (shown < page.Total)
                host.Err.WriteLine(
                    $"showing {page.Skip + 1}-{shown} of {page.Total}; use --skip {shown} for the next page."
                );
        }
        return ExitCodes.Ok;
    }

    /// <summary>Lấy trang danh sách: dùng alias offset cũ khi có --skip &gt; 0 (không kết hợp với --cursor), nếu không thì phân trang bằng cursor v1.</summary>
    private static async Task<(Listing? Listing, int? Exit)> FetchAsync(
        CliHost host,
        Session session,
        ListQuery query,
        CancellationToken ct
    )
    {
        if (query.Skip > 0)
        {
            if (query.Cursor is not null)
                return (null, host.UsageError("--skip cannot be combined with --cursor."));
            host.Err.WriteLine("--skip uses the deprecated API alias; prefer --cursor.");
            var legacy = await session.Client.ListAsync(query.Status, query.Skip, query.Take, ct);
            if (legacy.Error is { } legacyError)
                return (null, host.Fail(legacyError));
            return (new Listing(legacy.Value!.Items, legacy.Raw, null, legacy.Value), null);
        }

        var paged = await session.Client.ListPageAsync(query.Status, query.Take, query.Cursor, ct);
        if (paged.Error is { } error)
            return (null, host.Fail(error));
        return (new Listing(paged.Value!.Items, paged.Raw, paged.Value.NextCursor, null), null);
    }
}
