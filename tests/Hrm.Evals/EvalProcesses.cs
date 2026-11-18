using System.Diagnostics;
using System.Text;

namespace Hrm.Evals;

public sealed record CommandResult(int ExitCode, string Stdout, string Stderr);

public static class EvalProcesses
{
    public static async Task<CommandResult> RunAsync(
        string exe,
        string cwd,
        IReadOnlyList<string> args,
        CancellationToken ct,
        string? standardInput = null,
        TimeSpan? timeout = null
    )
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (timeout is not null)
            deadline.CancelAfter(timeout.Value);
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo(exe)
        {
            WorkingDirectory = cwd,
            UseShellExecute = false,
            RedirectStandardInput = standardInput is not null,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in args)
            process.StartInfo.ArgumentList.Add(arg);
        process.Start();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (standardInput is not null)
        {
            await process.StandardInput.WriteAsync(standardInput);
            process.StandardInput.Close();
        }
        try
        {
            await process.WaitForExitAsync(deadline.Token);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
            throw;
        }
        return new CommandResult(process.ExitCode, await stdout, await stderr);
    }

    public static async Task<string> GitAsync(
        string workspace,
        CancellationToken ct,
        params string[] args
    )
    {
        var result = await RunAsync("git", workspace, args, ct, timeout: TimeSpan.FromSeconds(30));
        if (result.ExitCode != 0)
            throw new InvalidOperationException($"git {string.Join(" ", args)}: {result.Stderr}");
        return result.Stdout;
    }

    public static void CopyFiles(string source, string destination)
    {
        // Walk the fixture tree ourselves: recursive enumeration may follow a directory
        // symlink before the old code had a chance to reject it.
        var pending = new Stack<(string Source, string Destination)>();
        pending.Push((source, destination));
        while (pending.Count > 0)
        {
            var (current, targetDirectory) = pending.Pop();
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Eval fixture contains a symbolic link.");
            Directory.CreateDirectory(targetDirectory);
            foreach (var file in Directory.GetFiles(current))
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("Eval fixture contains a symbolic link.");
                var relative = Path.GetRelativePath(source, file)
                    .Replace(Path.DirectorySeparatorChar, '/');
                if (!EvalCaseLoader.SafeRelativePath(relative))
                    throw new InvalidOperationException("Unsafe fixture path.");
                var output = Path.Combine(
                    destination,
                    relative.Replace('/', Path.DirectorySeparatorChar)
                );
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                CopyNormalizedTextFile(file, output);
            }
            foreach (var directory in Directory.GetDirectories(current))
            {
                // Verify before descending rather than enumerating symlink targets.
                if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("Eval fixture contains a symbolic link.");
                var relative = Path.GetRelativePath(source, directory)
                    .Replace(Path.DirectorySeparatorChar, '/');
                if (!EvalCaseLoader.SafeRelativePath(relative))
                    throw new InvalidOperationException("Unsafe fixture directory.");
                pending.Push(
                    (
                        directory,
                        Path.Combine(
                            destination,
                            relative.Replace('/', Path.DirectorySeparatorChar)
                        )
                    )
                );
            }
        }
    }

    private static void CopyNormalizedTextFile(string source, string destination)
    {
        var bytes = File.ReadAllBytes(source);
        if (bytes.Length == 0 || bytes.AsSpan().Contains((byte)0))
        {
            File.Copy(source, destination, overwrite: true);
            return;
        }

        var text = Encoding.UTF8.GetString(bytes);
        var normalized = text.Replace("\r\n", "\n").Replace("\r", "\n");
        File.WriteAllText(destination, normalized, new UTF8Encoding(false));
    }
}
