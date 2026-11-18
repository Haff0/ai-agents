namespace Hrm.Tests.Routing;

internal static class RepoRoot
{
    /// <summary>Walks up from the test output folder to the directory that holds AI-Tool-Management.sln.</summary>
    public static string Path()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (
            dir is not null
            && !File.Exists(System.IO.Path.Combine(dir.FullName, "AI-Tool-Management.sln"))
        )
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
