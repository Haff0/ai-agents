using System.CommandLine;
using System.CommandLine.Invocation;
using Hrm.Cli.Commands;
using Hrm.Cli.Config;

namespace Hrm.Cli;

/// <summary>
/// Ứng dụng <c>aitask</c>: dựng cây lệnh (System.CommandLine) và chạy. Mọi IO đi qua tham số nên test chạy được
/// với HttpClient/stdout/stdin/môi trường giả. Mã thoát: xem <see cref="ExitCodes"/>. API key không bao giờ được in ra.
/// </summary>
public sealed class AitaskApp
{
    /// <summary>Mã thoát khi người dùng ngắt bằng Ctrl+C (quy ước shell: 128 + SIGINT).</summary>
    public const int ExitInterrupted = 130;

    private readonly CliRuntime _runtime;

    public AitaskApp(
        HttpClient http,
        TextWriter stdout,
        TextWriter stderr,
        Func<string?> readStdin,
        Func<string, string?> env,
        AitaskOptions? options = null
    ) =>
        _runtime = new CliRuntime(
            http,
            stdout,
            stderr,
            readStdin,
            env,
            options ?? new AitaskOptions()
        );

    public async Task<int> RunAsync(string[] args, CancellationToken ct)
    {
        var root = BuildRoot(new CliHost(_runtime));

        if (args.Length == 0)
        {
            // Không có lệnh: in trợ giúp ra stderr và báo sai cú pháp.
            await root.Parse("--help").InvokeAsync(Configure(_runtime.Err), ct);
            return ExitCodes.Usage;
        }

        var parse = root.Parse(args);
        if (parse.Action is ParseErrorAction)
        {
            // "Required command was not provided" chỉ là hệ quả của lệnh sai/thiếu; không lặp lại khi đã có lỗi cụ thể hơn.
            var messages = parse.Errors.Select(e => e.Message).Distinct().ToList();
            if (messages.Count > 1)
                messages.RemoveAll(m =>
                    m.StartsWith("Required command was not provided", StringComparison.Ordinal)
                );
            foreach (var message in messages)
                await _runtime.Err.WriteLineAsync($"error: {message}");
            await _runtime.Err.WriteLineAsync("Run 'aitask --help' for usage.");
            return ExitCodes.Usage;
        }

        try
        {
            return await parse.InvokeAsync(Configure(_runtime.Out), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await _runtime.Err.WriteLineAsync("interrupted.");
            return ExitInterrupted;
        }
        catch (ConfigException ex)
        {
            await _runtime.Err.WriteLineAsync($"error: {ex.Message}");
            return ExitCodes.Error;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            await _runtime.Err.WriteLineAsync($"error: unexpected failure: {ex.Message}");
            if (_runtime.Env("AITASK_DEBUG") == "1")
                await _runtime.Err.WriteLineAsync(ex.ToString());
            return ExitCodes.Error;
        }
    }

    /// <summary>Cây lệnh đầy đủ; public để test và để sinh script completion.</summary>
    internal static RootCommand BuildRoot(CliHost host)
    {
        var root = new RootCommand(
            "aitask - submit and follow AI coding requests from the command line."
        );
        root.Options.Add(host.Url);
        root.Options.Add(host.ApiKey);
        root.Options.Add(host.Json);

        root.Subcommands.Add(SubmitCommand.Create(host));
        root.Subcommands.Add(PreviewCommand.Create(host));
        root.Subcommands.Add(PlanCommands.Create(host));
        root.Subcommands.Add(QueryCommands.Status(host));
        root.Subcommands.Add(QueryCommands.List(host));
        root.Subcommands.Add(QueryCommands.Result(host));
        root.Subcommands.Add(LifecycleCommands.Watch(host));
        root.Subcommands.Add(LifecycleCommands.Cancel(host));
        root.Subcommands.Add(LifecycleCommands.Retry(host));
        root.Subcommands.Add(AccountCommands.Login(host));
        root.Subcommands.Add(AccountCommands.Logout(host));
        root.Subcommands.Add(AccountCommands.Config(host));
        root.Subcommands.Add(CompletionCommand.Create(host, () => root));
        return root;
    }

    private InvocationConfiguration Configure(TextWriter output) =>
        new()
        {
            Output = output,
            Error = _runtime.Err,
            EnableDefaultExceptionHandler = false, // tự xử lý lỗi để mã thoát và thông báo thống nhất
            ProcessTerminationTimeout = null, // Ctrl+C do Program.cs xử lý qua CancellationToken
        };
}
