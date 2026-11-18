using System.Diagnostics;
using System.Text;

namespace Hrm.Infrastructure.Workspace;

internal sealed record GitResult(
    int ExitCode,
    string StdOut,
    string StdErr,
    bool OutputTruncated = false
)
{
    public bool Ok => ExitCode == 0;
}

internal static class GitRunner
{
    public static async Task<GitResult> RunAsync(
        string gitExecutable,
        string workingDirectory,
        IEnumerable<string> args,
        CancellationToken ct,
        int timeoutSeconds = 600,
        IDictionary<string, string>? env = null,
        int maxOutputChars = int.MaxValue
    )
    {
        var psi = new ProcessStartInfo(gitExecutable)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        var arguments = args.ToArray();
        foreach (var a in arguments)
            psi.ArgumentList.Add(a);
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.Environment["GCM_INTERACTIVE"] = "never";
        psi.Environment["GIT_SSH_COMMAND"] = "ssh -o BatchMode=yes";
        if (env != null)
            foreach (var kv in env)
                psi.Environment[kv.Key] = kv.Value;

        // Configure repository-scoped credentials after all custom environment overrides.
        var originalArguments = psi.ArgumentList.ToArray();
        psi.ArgumentList.Clear();
        Hrm.Infrastructure.MultiRepo.RepositoryGitCredentials.Configure(psi, originalArguments);
        foreach (var argument in originalArguments)
            psi.ArgumentList.Add(argument);
        using var process = new Process { StartInfo = psi };
        process.Start();
        process.StandardInput.Close();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        var stdout = ReadAsync(process.StandardOutput);
        var stderr = ReadAsync(process.StandardError);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            var output = await stdout;
            var error = await stderr;
            return new GitResult(
                process.ExitCode,
                output.Text,
                error.Text,
                output.Truncated || error.Truncated
            );
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch
            { /* already exited */
            }
            throw;
        }
        async Task<(string Text, bool Truncated)> ReadAsync(StreamReader reader)
        {
            var kept = new StringBuilder();
            var truncated = false;
            var buffer = new char[16384];
            int read;
            while ((read = await reader.ReadAsync(buffer.AsMemory(), timeout.Token)) > 0)
            {
                var room = Math.Max(0, maxOutputChars - kept.Length);
                kept.Append(buffer, 0, Math.Min(room, read));
                truncated |= read > room;
            }
            return (kept.ToString(), truncated);
        }
    }
}
