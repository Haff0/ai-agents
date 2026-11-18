using System.CommandLine;

namespace Hrm.Cli.Commands;

/// <summary>Nhóm tuỳ chọn chờ request kết thúc, dùng chung cho submit / retry / cancel / watch.</summary>
internal sealed class WaitOptions
{
    private WaitOptions(Option<bool>? wait, Option<double> timeout, Option<double?> poll)
    {
        Wait = wait;
        Timeout = timeout;
        Poll = poll;
    }

    public Option<bool>? Wait { get; }
    public Option<double> Timeout { get; }
    public Option<double?> Poll { get; }

    public static WaitOptions AddTo(
        Command command,
        double defaultTimeoutSeconds,
        bool withWaitFlag
    )
    {
        Option<bool>? wait = null;
        if (withWaitFlag)
        {
            wait = new Option<bool>("--wait")
            {
                Description =
                    "Wait until the request finishes, then print the result (exit code reflects the final state).",
            };
            command.Options.Add(wait);
        }

        var timeout = new Option<double>("--timeout")
        {
            HelpName = "seconds",
            Description =
                defaultTimeoutSeconds > 0
                    ? "Give up waiting after this many seconds (0 = no limit)."
                    : "Stop after this many seconds (default: no limit).",
            DefaultValueFactory = _ => defaultTimeoutSeconds,
        };
        timeout.Validators.Add(result =>
        {
            if (result.GetValueOrDefault<double>() < 0)
                result.AddError("--timeout must be 0 or greater.");
        });

        var poll = new Option<double?>("--poll")
        {
            HelpName = "seconds",
            Description =
                "Poll the status every N seconds instead of using the event stream (for proxies that buffer SSE).",
        };
        poll.Validators.Add(result =>
        {
            if (result.GetValueOrDefault<double?>() is <= 0)
                result.AddError("--poll must be greater than 0.");
        });

        command.Options.Add(timeout);
        command.Options.Add(poll);
        return new WaitOptions(wait, timeout, poll);
    }

    public bool ShouldWait(ParseResult parse) => Wait is not null && parse.GetValue(Wait);

    public TimeSpan? PollInterval(ParseResult parse) =>
        parse.GetValue(Poll) is { } seconds ? TimeSpan.FromSeconds(seconds) : null;

    /// <summary>Thời gian chờ tối đa; <c>null</c> khi không giới hạn (giá trị 0).</summary>
    public TimeSpan? TimeoutOf(ParseResult parse) =>
        parse.GetValue(Timeout) is > 0 and var seconds ? TimeSpan.FromSeconds(seconds) : null;
}
