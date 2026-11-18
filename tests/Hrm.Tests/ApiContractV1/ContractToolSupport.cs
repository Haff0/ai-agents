using System.Diagnostics;

namespace Hrm.Tests.ApiContractV1;

internal static class ContractToolSupport
{
    public static string Root
    {
        get
        {
            for (
                var path = new DirectoryInfo(Directory.GetCurrentDirectory());
                path is not null;
                path = path.Parent
            )
                if (File.Exists(Path.Combine(path.FullName, "scripts/api-contract.py")))
                    return path.FullName;
            throw new DirectoryNotFoundException("Contract repository root unavailable.");
        }
    }

    public static async Task<(int Exit, string Output)> RunAsync(
        string executable,
        params string[] arguments
    )
    {
        var info = new ProcessStartInfo(executable)
        {
            WorkingDirectory = Root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);
        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(true);
            throw;
        }
        return (process.ExitCode, await stdout + await stderr);
    }
}
