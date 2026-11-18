namespace Hrm.Tests.Ops;

public sealed class RestoreDrillSafetyTests
{
    [PowerShellFact]
    public void Drill_khong_duoc_tu_xoa_database_da_ton_tai()
    {
        using var sandbox = new FakePgSandbox();
        var dump = Path.Combine(sandbox.BackupDir, "hrm-hrm-20261013-000000Z.dump");
        File.WriteAllText(dump, "PGDMP-FAKE");
        sandbox.Env["FAKE_DB_EXISTS"] = "1";
        sandbox.Env["FAKE_TABLES"] = "1";

        var args = new[]
        {
            "-Drill",
            "-Database",
            "hrm",
            "-BackupFile",
            dump,
            "-OutDir",
            sandbox.BackupDir,
        }
            .Concat(sandbox.ToolArgs())
            .ToArray();
        var result = sandbox.Run("restore-postgres.ps1", args);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("đã tồn tại", result.Stderr);
        Assert.DoesNotContain(
            sandbox.Calls,
            command => command.Contains("DROP DATABASE", StringComparison.OrdinalIgnoreCase)
        );
        Assert.DoesNotContain(
            sandbox.Calls,
            command => command.Contains("CREATE DATABASE", StringComparison.OrdinalIgnoreCase)
        );
    }
}
