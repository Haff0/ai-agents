using System.Diagnostics;

namespace Hrm.Tests.Workspace;

internal sealed class TempDir : IDisposable
{
    public string Path { get; } =
        System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "hrm-test-" + Guid.NewGuid().ToString("N")
        );

    public TempDir() => Directory.CreateDirectory(Path);

    public string Sub(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        if (!Directory.Exists(Path))
            return;
        foreach (var f in Directory.EnumerateFiles(Path, "*", SearchOption.AllDirectories))
        {
            try
            {
                File.SetAttributes(f, FileAttributes.Normal);
            }
            catch { }
        }
        try
        {
            Directory.Delete(Path, true);
        }
        catch { }
    }
}

internal static class GitTestHelper
{
    public static string Git(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = dir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (
            var a in new[]
            {
                "-c",
                "user.name=test",
                "-c",
                "user.email=test@example.com",
                "-c",
                "commit.gpgsign=false",
            }
        )
            psi.ArgumentList.Add(a);
        foreach (var a in args)
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEnd();
        var stderr = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0)
            throw new InvalidOperationException($"git {string.Join(' ', args)} failed: {stderr}");
        return stdout;
    }

    /// <summary>Creates a repo on branch main with one commit (src/a.cs, README.md).</summary>
    public static string CreateRepo(string dir)
    {
        Directory.CreateDirectory(dir);
        Git(dir, "init", "-b", "main");
        Directory.CreateDirectory(System.IO.Path.Combine(dir, "src"));
        File.WriteAllText(System.IO.Path.Combine(dir, "src", "a.cs"), "class A {}\n");
        File.WriteAllText(System.IO.Path.Combine(dir, "README.md"), "hello\n");
        Git(dir, "add", "-A");
        Git(dir, "commit", "-m", "init");
        return Git(dir, "rev-parse", "HEAD").Trim();
    }

    public static string FileUrl(string path) => new Uri(path).AbsoluteUri;
}
