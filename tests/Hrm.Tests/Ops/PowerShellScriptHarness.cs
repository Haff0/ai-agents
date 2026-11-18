using System.Diagnostics;
using System.Text;

namespace Hrm.Tests.Ops;

/// <summary>
/// Chạy script PowerShell thật (scripts/*.ps1) với pg_dump/pg_restore/psql GIẢ (cũng là .ps1) để kiểm chứng logic của script
/// (đặt tên, kiểm tra bản sao, xoay vòng, từ chối ghi đè, đối chiếu, diễn tập) khi máy không có Postgres.
/// Tự Skip khi không có PowerShell (cần <c>pwsh</c> hoặc Windows PowerShell).
/// </summary>
internal static class PowerShellHost
{
    public static string? Find()
    {
        foreach (var candidate in new[] { "pwsh", "powershell" })
        {
            foreach (
                var dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(
                    Path.PathSeparator
                )
            )
            {
                if (string.IsNullOrWhiteSpace(dir))
                    continue;
                foreach (
                    var ext in OperatingSystem.IsWindows()
                        ? new[] { ".exe" }
                        : new[] { string.Empty }
                )
                {
                    var full = Path.Combine(dir.Trim('"'), candidate + ext);
                    if (File.Exists(full))
                        return full;
                }
            }
        }

        return null;
    }
}

[AttributeUsage(AttributeTargets.Method)]
internal sealed class PowerShellFactAttribute : FactAttribute
{
    public PowerShellFactAttribute()
    {
        if (PowerShellHost.Find() is null)
            Skip = "Bỏ qua: không tìm thấy pwsh/powershell trên PATH.";
    }
}

/// <summary>Thư mục tạm chứa công cụ giả, nhật ký gọi và thư mục sao lưu.</summary>
internal sealed class FakePgSandbox : IDisposable
{
    public string Root { get; } =
        Path.Combine(Path.GetTempPath(), "hrm-ops-" + Guid.NewGuid().ToString("N"));
    public string BackupDir => Path.Combine(Root, "backups");
    public string LogFile => Path.Combine(Root, "calls.log");
    public string PgDump => Path.Combine(Root, "pg_dump.ps1");
    public string PgRestore => Path.Combine(Root, "pg_restore.ps1");
    public string Psql => Path.Combine(Root, "psql.ps1");
    public Dictionary<string, string> Env { get; } = new();

    public FakePgSandbox()
    {
        Directory.CreateDirectory(BackupDir);
        File.WriteAllText(
            PgDump,
            """
            Add-Content -LiteralPath $env:FAKE_LOG -Value ('pg_dump ' + ($args -join ' '))
            if ($env:FAKE_DUMP_FAIL -eq '1') { exit 3 }
            $i = [array]::IndexOf($args, '--file')
            Set-Content -LiteralPath $args[$i + 1] -Value 'PGDMP-FAKE'
            exit 0
            """
        );
        File.WriteAllText(
            PgRestore,
            """
            Add-Content -LiteralPath $env:FAKE_LOG -Value ('pg_restore ' + ($args -join ' '))
            if ($args -contains '--list') { Write-Output '; Archive created by fake pg_dump'; exit 0 }
            if ($env:FAKE_RESTORE_FAIL -eq '1') { exit 4 }
            exit 0
            """
        );
        File.WriteAllText(
            Psql,
            """
            Add-Content -LiteralPath $env:FAKE_LOG -Value ('psql ' + ($args -join ' '))
            $i = [array]::IndexOf($args, '-c')
            $sql = $args[$i + 1]
            if ($sql -like '*query_to_xml*') { 'WorkRequests=' + $env:FAKE_COUNT_WR; 'AgentRuns=5'; exit 0 }
            if ($sql -like '*pg_database*') { if ($env:FAKE_DB_EXISTS -eq '1') { '1' }; exit 0 }
            if ($sql -like '*information_schema.tables*') { $env:FAKE_TABLES; exit 0 }
            exit 0
            """
        );
        Env["FAKE_LOG"] = LogFile;
        Env["FAKE_COUNT_WR"] = "12";
    }

    public string[] Calls =>
        File.Exists(LogFile) ? File.ReadAllLines(LogFile) : Array.Empty<string>();

    public string[] ToolArgs() =>
        new[] { "-PgDump", PgDump, "-PgRestore", PgRestore, "-Psql", Psql };

    /// <summary>Chạy một script trong thư mục scripts/ của repo; trả về (mã thoát, stdout, stderr).</summary>
    public (int ExitCode, string Stdout, string Stderr) Run(string script, params string[] args)
    {
        var host =
            PowerShellHost.Find() ?? throw new InvalidOperationException("Không có PowerShell.");
        var scriptPath = Path.Combine(Hrm.Tests.Routing.RepoRoot.Path(), "scripts", script);

        var psi = new ProcessStartInfo(host)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Root,
        };
        foreach (
            var a in new[]
            {
                "-NoProfile",
                "-NonInteractive",
                "-ExecutionPolicy",
                "Bypass",
                "-File",
                scriptPath,
            }
        )
            psi.ArgumentList.Add(a);
        foreach (var a in args)
            psi.ArgumentList.Add(a);
        foreach (var (k, v) in Env)
            psi.Environment[k] = v;

        using var process = Process.Start(psi)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(120_000))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"Script {script} chạy quá 120s.");
        }

        return (process.ExitCode, stdout.Result, stderr.Result);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
