using System.CommandLine;
using System.Text.Json;
using Hrm.Cli.Client;
using Hrm.Contracts.WorkRequests;

namespace Hrm.Cli.Commands;

/// <summary>Các lệnh tác động tới vòng đời request: <c>watch</c>, <c>cancel</c>, <c>retry</c>.</summary>
internal static class LifecycleCommands
{
    public static Command Watch(CliHost host)
    {
        var command = new Command(
            "watch",
            "Follow a request in real time until it finishes. Exit code reflects the final state (0 ok, 3 failed, 4 cancelled)."
        );
        var id = new Argument<Guid>("id")
        {
            Description = "Request id printed by 'aitask submit'.",
        };
        command.Arguments.Add(id);
        var wait = WaitOptions.AddTo(command, defaultTimeoutSeconds: 0, withWaitFlag: false);

        command.SetAction(
            async (parse, ct) =>
            {
                if (!host.TryOpen(parse, out var session, out var exit))
                    return exit;

                using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
                if (wait.TimeoutOf(parse) is { } limit)
                    linked.CancelAfter(limit);

                var watcher = new StatusWatcher(
                    session.Client,
                    host.Rt.Delay,
                    host.Rt.Options.Watch with
                    {
                        PollInterval = wait.PollInterval(parse),
                    }
                )
                {
                    OnChange = (ev, raw) =>
                    {
                        if (session.Json)
                        {
                            host.Out.WriteLine(raw.ReplaceLineEndings(" "));
                            return;
                        }

                        host.Out.WriteLine($"status: {ev.Status}");
                        if (!string.IsNullOrWhiteSpace(ev.Summary))
                            host.Out.WriteLine(
                                $"summary: {Output.TextFormat.Sanitize(ev.Summary)}"
                            );
                    },
                    OnNotice = message => host.Err.WriteLine(message),
                };

                WatchOutcome outcome;
                try
                {
                    outcome = await watcher.RunAsync(parse.GetValue(id), linked.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    host.Err.WriteLine(
                        $"error: stopped watching after the timeout (last status: {watcher.LastStatus?.ToString() ?? "unknown"})."
                    );
                    return ExitCodes.Error;
                }

                return outcome.Error is { } error
                    ? host.Fail(error)
                    : ExitCodes.ForState(outcome.Final!.Status);
            }
        );
        return command;
    }

    public static Command Cancel(CliHost host)
    {
        var command = new Command(
            "cancel",
            "Cancel a queued or running request (the AI process is stopped)."
        );
        var id = new Argument<Guid>("id")
        {
            Description = "Request id printed by 'aitask submit'.",
        };
        var outFile = new Option<string?>("--out")
        {
            HelpName = "file",
            Description = "With --wait: save the run's result.json to this file.",
        };
        command.Arguments.Add(id);
        command.Options.Add(outFile);
        var wait = WaitOptions.AddTo(command, defaultTimeoutSeconds: 120, withWaitFlag: true);

        command.SetAction(
            async (parse, ct) =>
            {
                if (!host.TryOpen(parse, out var session, out var exit))
                    return exit;

                var requestId = parse.GetValue(id);
                var accepted = await session.Client.CancelAsync(requestId, ct);
                if (accepted.Error is { } error)
                    return host.Fail(error);

                if (!wait.ShouldWait(parse))
                {
                    await host.Out.WriteLineAsync(
                        session.Json
                            ? JsonSerializer.Serialize(new { id = requestId })
                            : $"cancelling {requestId}"
                    );
                    return ExitCodes.Ok;
                }

                host.Err.WriteLine($"cancelling {requestId}");
                // Với lệnh cancel, Cancelled là thành công. Completed nghĩa là request xong trước khi kịp huỷ → không đạt mục đích.
                return await host.WaitAndReportAsync(
                    session,
                    requestId,
                    wait,
                    parse,
                    parse.GetValue(outFile),
                    ct,
                    state =>
                        state switch
                        {
                            WorkRequestState.Cancelled => ExitCodes.Ok,
                            WorkRequestState.Completed => ExitCodes.Error,
                            _ => ExitCodes.ForState(state),
                        }
                );
            }
        );
        return command;
    }

    public static Command Retry(CliHost host)
    {
        var command = new Command(
            "retry",
            "Run a Failed or Cancelled request again and print the id to follow."
        );
        var id = new Argument<Guid>("id")
        {
            Description = "Request id of a Failed or Cancelled request.",
        };
        var mode = new Option<string>("--mode")
        {
            Description =
                "append (default): run again on the same request (adds a run); new: create a new request with the same content.",
            DefaultValueFactory = _ => "append",
        };
        mode.AcceptOnlyFromAmong("append", "new");
        var outFile = new Option<string?>("--out")
        {
            HelpName = "file",
            Description = "With --wait: save the run's result.json to this file.",
        };
        command.Arguments.Add(id);
        command.Options.Add(mode);
        command.Options.Add(outFile);
        var wait = WaitOptions.AddTo(command, defaultTimeoutSeconds: 1800, withWaitFlag: true);

        command.SetAction(
            async (parse, ct) =>
            {
                if (!host.TryOpen(parse, out var session, out var exit))
                    return exit;

                var accepted = await session.Client.RetryAsync(
                    parse.GetValue(id),
                    parse.GetValue(mode) == "new",
                    ct
                );
                if (accepted.Error is { } error)
                    return host.Fail(error);

                var newId = accepted.Value!.Id;
                if (!wait.ShouldWait(parse))
                {
                    await host.Out.WriteLineAsync(
                        session.Json
                            ? JsonSerializer.Serialize(new { id = newId })
                            : newId.ToString()
                    );
                    return ExitCodes.Ok;
                }

                host.Err.WriteLine($"queued {newId}");
                return await host.WaitAndReportAsync(
                    session,
                    newId,
                    wait,
                    parse,
                    parse.GetValue(outFile),
                    ct
                );
            }
        );
        return command;
    }
}
