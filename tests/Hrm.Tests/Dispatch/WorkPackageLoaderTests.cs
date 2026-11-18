using Hrm.Application.Features.Dispatch;
using Hrm.Tests.Workspace;

namespace Hrm.Tests.Dispatch;

public class WorkPackageLoaderTests : IDisposable
{
    private readonly TempDir _tmp = new();

    public void Dispose() => _tmp.Dispose();

    private string Write(string name, string content)
    {
        var path = Path.Combine(_tmp.Path, name);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void LoadsPackagesAndBuildsGraph_IgnoringReadmeAndUnderscoreFiles()
    {
        Write("PKG-1.md", Pkg.FrontMatter(id: "PKG-1", scopeBlock: "files_scope:\n  - src/a/**"));
        Write(
            "PKG-2.md",
            Pkg.FrontMatter(
                id: "PKG-2",
                scopeBlock: "files_scope:\n  - src/b/**",
                extra: "depends_on: [PKG-1]"
            )
        );
        Write("README.md", "# không phải package");
        Write("_draft.md", "# nháp");
        Write("notes.txt", "x");

        var result = WorkPackageLoader.LoadDirectory(_tmp.Path, "003");

        Assert.True(result.Ok, string.Join("; ", result.Issues));
        Assert.Equal(new[] { "PKG-1", "PKG-2" }, result.Graph.Packages.Select(p => p.Id));
    }

    [Fact]
    public void MissingDirectory_IsError()
    {
        var result = WorkPackageLoader.LoadDirectory(Path.Combine(_tmp.Path, "nope"), "003");
        Assert.False(result.Ok);
        Assert.Contains(result.Issues, i => i.Code == PackageIssueCodes.Io);
    }

    [Fact]
    public void BrokenFile_ReportsItsName_AndSkipsGraphNoise()
    {
        Write("good.md", Pkg.FrontMatter(id: "PKG-1"));
        Write("bad.md", "không có front-matter");
        Write(
            "dep.md",
            Pkg.FrontMatter(
                id: "PKG-3",
                scopeBlock: "files_scope:\n  - src/c/**",
                extra: "depends_on: [PKG-2]"
            )
        );

        var result = WorkPackageLoader.LoadDirectory(_tmp.Path, "003");

        Assert.False(result.Ok);
        Assert.Contains(
            result.Issues,
            i => i.Code == PackageIssueCodes.FrontMatter && i.Source == "bad.md"
        );
        // PKG-3 phụ thuộc PKG-2 (không tồn tại) nhưng lỗi file hỏng phải đứng một mình, không kèm lỗi suy ra.
        Assert.DoesNotContain(result.Issues, i => i.Code == PackageIssueCodes.UnknownDependency);
    }

    [Fact]
    public void FilesOfAnotherPlan_AreRejected()
    {
        Write("a.md", Pkg.FrontMatter(plan: "004"));
        var result = WorkPackageLoader.LoadDirectory(_tmp.Path, "003");
        Assert.Contains(result.Issues, i => i.Code == PackageIssueCodes.PlanMismatch);
    }

    [Fact]
    public void ScopeOverlap_SurfacesAsIssue()
    {
        Write("a.md", Pkg.FrontMatter(id: "A", scopeBlock: "files_scope:\n  - src/**"));
        Write("b.md", Pkg.FrontMatter(id: "B", scopeBlock: "files_scope:\n  - src/x.cs"));

        var result = WorkPackageLoader.LoadDirectory(_tmp.Path, "003");

        Assert.False(result.Ok);
        Assert.Contains(result.Issues, i => i.Code == PackageIssueCodes.ScopeOverlap);
    }
}

public class CommandLineSplitterTests
{
    [Theory]
    [InlineData("dotnet build", new[] { "dotnet", "build" })]
    [InlineData(
        "  dotnet   test --filter \"Category!=Integration\"  ",
        new[] { "dotnet", "test", "--filter", "Category!=Integration" }
    )]
    [InlineData("git commit -m 'hai từ'", new[] { "git", "commit", "-m", "hai từ" })]
    [InlineData("echo \"\"", new[] { "echo", "" })]
    [InlineData("", new string[0])]
    public void Split(string line, string[] expected) =>
        Assert.Equal(expected, CommandLineSplitter.Split(line));
}
