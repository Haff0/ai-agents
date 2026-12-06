using System.Net;
using System.Security.Cryptography;

namespace RunsReader;

public sealed record ReaderOptions(string RunsRoot, string Token, string TokenPath, int Port, string KitRoot)
{
    public static ReaderOptions Load(string[] args)
    {
        var portValue = ValueAfter(args, "--port") ?? Environment.GetEnvironmentVariable("RUNS_DASHBOARD_PORT");
        var port = int.TryParse(portValue, out var configuredPort) ? configuredPort : 8766;
        var kitRoot = ValueAfter(args, "--kit-root") ?? FindKitRoot();
        var configuredRunsRoot = Environment.GetEnvironmentVariable("AI_RUNS_DIR");
        var defaultRunsRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AiKit", "runs");
        var runsRoot = Path.GetFullPath(string.IsNullOrWhiteSpace(configuredRunsRoot) ? defaultRunsRoot : configuredRunsRoot);
        var tokenPath = Path.Combine(Directory.GetParent(runsRoot)?.FullName ?? runsRoot, "runs-dashboard", "token.txt");
        var token = Environment.GetEnvironmentVariable("RUNS_DASHBOARD_TOKEN");
        if (string.IsNullOrWhiteSpace(token))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(tokenPath)!);
            if (!File.Exists(tokenPath)) File.WriteAllText(tokenPath, Convert.ToHexString(RandomNumberGenerator.GetBytes(24)));
            token = File.ReadAllText(tokenPath).Trim();
        }
        if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        return new(runsRoot, token, tokenPath, port, kitRoot);
    }

    private static string? ValueAfter(string[] args, string name)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    private static string FindKitRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "ai", "project.json"))) return dir.FullName;
        throw new DirectoryNotFoundException("Could not locate kit root; pass --kit-root.");
    }
}


