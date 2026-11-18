using Hrm.Application.Abstractions.Sandbox;
using Hrm.Application.Features.Dispatch;

namespace Hrm.Application.Abstractions.MultiRepo;

public sealed record RepoVerificationPolicy(
    bool AllowNetwork,
    IReadOnlyList<SandboxMount> ReadOnlyMounts
);

public static class RepoVerificationContext
{
    private static readonly AsyncLocal<RepoVerificationPolicy?> Slot = new();
    public static RepoVerificationPolicy? Current => Slot.Value;

    public static IDisposable Enter(RepoVerificationPolicy value)
    {
        var previous = Slot.Value;
        Slot.Value = value;
        return new Restore(previous);
    }

    private sealed class Restore(RepoVerificationPolicy? previous) : IDisposable
    {
        public void Dispose() => Slot.Value = previous;
    }

    public static void ValidateCommands(IReadOnlyList<string> commands)
    {
        if (commands.Count is < 1 or > 10)
            throw new MultiRepoException("Declare 1..10 verification commands.");
        foreach (var command in commands)
        {
            if (
                string.IsNullOrWhiteSpace(command)
                || command.Length > 1000
                || command.Contains('\n')
                || command.Contains('\r')
            )
                throw new MultiRepoException("Invalid bounded verification command.");
            var argv = CommandLineSplitter.Split(command);
            if (
                argv.Count == 0
                || !new[]
                {
                    "dotnet",
                    "npm",
                    "node",
                    "python",
                    "python3",
                    "pytest",
                    "go",
                    "cargo",
                    "mvn",
                    "gradle",
                }.Contains(argv[0])
            )
                throw new MultiRepoException("Verification executable is not allowlisted.");
        }
    }
}
