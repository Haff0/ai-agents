using System.CommandLine;

namespace Hrm.Cli.Commands;

internal static class CompletionCommand
{
    public static Command Create(CliHost host, Func<Command> root)
    {
        var command = new Command(
            "completion",
            "Print a shell completion script (bash, zsh or powershell) to stdout."
        );
        var shell = new Argument<string>("shell") { Description = "Target shell." };
        shell.AcceptOnlyFromAmong(CompletionScripts.Shells);
        command.Arguments.Add(shell);

        command.SetAction(
            async (parse, ct) =>
            {
                var script = CompletionScripts.Generate(parse.GetValue(shell)!, root());
                if (script is null)
                    return host.UsageError($"unsupported shell '{parse.GetValue(shell)}'.");
                await host.Out.WriteAsync(script);
                return ExitCodes.Ok;
            }
        );
        return command;
    }
}
