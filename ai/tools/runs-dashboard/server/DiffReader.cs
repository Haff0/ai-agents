using System.Diagnostics;
using System.Text;

namespace RunsReader;

public sealed class DiffReader(ReaderOptions options, RunsStore store)
{
    public async Task<object?> ListAsync(string id, CancellationToken cancellationToken)
    {
        var worktree = store.Worktree(id);
        if (string.IsNullOrWhiteSpace(worktree)) return new { ok = false, error = "Run has no worktree." };
        var result = await RunGatewayAsync(worktree, ["status", "--porcelain=v1", "-uall"], cancellationToken);
        if (result.ExitCode != 0) return new { ok = false, error = result.Error };
        var files = result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => new { path = line.Length > 3 ? line[3..].Trim() : "", status = line[..Math.Min(2, line.Length)].Trim() }).ToArray();
        return new { ok = true, worktree, files };
    }

    public async Task<object?> FileAsync(string id, string relativePath, CancellationToken cancellationToken)
    {
        var worktree = store.Worktree(id);
        if (string.IsNullOrWhiteSpace(worktree)) return new { ok = false, error = "Run has no worktree." };
        if (Path.IsPathRooted(relativePath) || relativePath.Contains("..", StringComparison.Ordinal)) return null;
        var full = Path.GetFullPath(Path.Combine(worktree, relativePath));
        if (!full.StartsWith(Path.GetFullPath(worktree).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return null;
        var original = await RunGatewayAsync(worktree, ["show", $"HEAD:{relativePath.Replace('\\', '/')}"], cancellationToken);
        var modified = File.Exists(full) ? await File.ReadAllTextAsync(full, cancellationToken) : "";
        return new { ok = true, path = relativePath, original = Cap(original.Output), modified = Cap(modified) };
    }

    private async Task<(int ExitCode, string Output, string Error)> RunGatewayAsync(string cwd, string[] args, CancellationToken ct)
    {
        var script = Path.Combine(options.KitRoot, "ai", "tools", "git", "Invoke-Git.ps1");
        var start = new ProcessStartInfo("pwsh") { WorkingDirectory = cwd, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        start.Environment["AI_SKIP_ACTIVITY"] = "1";
        foreach (var arg in new[] { "-NoProfile", "-File", script, "-C", cwd }.Concat(args)) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the Git gateway.");
        var stdout = process.StandardOutput.ReadToEndAsync(ct); var stderr = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        return (process.ExitCode, await stdout, await stderr);
    }
    private static string Cap(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        return bytes.Length <= 500_000 ? text : Encoding.UTF8.GetString(bytes, 0, 500_000);
    }
}

