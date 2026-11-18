using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Features.Dispatch;

namespace Hrm.Tests.Dispatch;

public class PackageGraphTests
{
    [Fact]
    public void ValidDag_IsTopologicallyOrdered_WithLevels()
    {
        var graph = PackageGraph.Build(
            new[]
            {
                Pkg.Make("C", dependsOn: new[] { "A", "B" }),
                Pkg.Make("A"),
                Pkg.Make("B"),
                Pkg.Make("D", dependsOn: new[] { "C" }),
            }
        );

        Assert.True(graph.IsValid, string.Join("; ", graph.Issues));
        // A, B giữ thứ tự khai báo (C khai báo trước nhưng phải đứng sau A và B).
        Assert.Equal(new[] { "A", "B", "C", "D" }, graph.Packages.Select(p => p.Id));
        var levels = graph.Levels();
        Assert.Equal(3, levels.Count);
        Assert.Equal(new[] { "A", "B" }, levels[0].Select(p => p.Id));
        Assert.Equal(new[] { "C" }, levels[1].Select(p => p.Id));
        Assert.Equal(new[] { "D" }, levels[2].Select(p => p.Id));
        Assert.Equal("003", graph.PlanId);
    }

    [Fact]
    public void Ancestors_AreTransitive()
    {
        var graph = PackageGraph.Build(
            new[]
            {
                Pkg.Make("A"),
                Pkg.Make("B", dependsOn: new[] { "A" }),
                Pkg.Make("C", dependsOn: new[] { "B" }),
                Pkg.Make("X"),
            }
        );

        Assert.Equal(new[] { "A", "B" }, graph.AncestorsOf("C").OrderBy(x => x));
        Assert.True(graph.AreOrdered("A", "C"));
        Assert.False(graph.AreOrdered("A", "X"));
    }

    [Fact]
    public void Cycle_IsDetected_WithPath()
    {
        var graph = PackageGraph.Build(
            new[]
            {
                Pkg.Make("A", dependsOn: new[] { "C" }),
                Pkg.Make("B", dependsOn: new[] { "A" }),
                Pkg.Make("C", dependsOn: new[] { "B" }),
                Pkg.Make("OK"),
            }
        );

        Assert.False(graph.IsValid);
        var cycle = Assert.Single(graph.Issues, i => i.Code == PackageIssueCodes.Cycle);
        Assert.Contains("A", cycle.Message);
        Assert.Contains("B", cycle.Message);
        Assert.Contains("C", cycle.Message);
        Assert.Empty(graph.Packages);
    }

    [Fact]
    public void SelfDependency_UnknownDependency_AndDuplicateId_AreErrors()
    {
        var graph = PackageGraph.Build(
            new[]
            {
                Pkg.Make("A", dependsOn: new[] { "A" }),
                Pkg.Make("B", dependsOn: new[] { "NOPE" }),
                Pkg.Make("B"),
            }
        );

        Assert.False(graph.IsValid);
        Assert.Contains(graph.Issues, i => i.Code == PackageIssueCodes.SelfDependency);
        Assert.Contains(graph.Issues, i => i.Code == PackageIssueCodes.UnknownDependency);
        Assert.Contains(graph.Issues, i => i.Code == PackageIssueCodes.DuplicateId);
    }

    [Fact]
    public void ParallelPackagesWithOverlappingScope_AreRejected()
    {
        var graph = PackageGraph.Build(
            new[]
            {
                Pkg.Make("A", scope: new[] { "src/Hrm.Worker/**" }),
                Pkg.Make("B", scope: new[] { "src/Hrm.Worker/Agents/*.cs" }),
            }
        );

        Assert.False(graph.IsValid);
        var issue = Assert.Single(graph.Issues, i => i.Code == PackageIssueCodes.ScopeOverlap);
        Assert.True(issue.IsError);
        Assert.Contains("A", issue.Message);
        Assert.Contains("B", issue.Message);
    }

    [Fact]
    public void OverlappingScope_IsFine_WhenPackagesAreOrderedByDependency()
    {
        var graph = PackageGraph.Build(
            new[]
            {
                Pkg.Make("A", scope: new[] { "src/Hrm.Worker/**" }),
                Pkg.Make(
                    "B",
                    dependsOn: new[] { "A" },
                    scope: new[] { "src/Hrm.Worker/Agents/*.cs" }
                ),
                Pkg.Make("C", dependsOn: new[] { "B" }, scope: new[] { "src/Hrm.Worker/**" }),
            }
        );

        Assert.True(graph.IsValid, string.Join("; ", graph.Issues));
    }

    [Fact]
    public void OverlapThroughTransitiveOrder_IsFine_ButSiblingsStillConflict()
    {
        // A -> B -> C: A và C bị tuần tự hoá gián tiếp. D độc lập chồng lấn với B => lỗi.
        var graph = PackageGraph.Build(
            new[]
            {
                Pkg.Make("A", scope: new[] { "shared/**" }),
                Pkg.Make("B", dependsOn: new[] { "A" }, scope: new[] { "other/**" }),
                Pkg.Make("C", dependsOn: new[] { "B" }, scope: new[] { "shared/**" }),
                Pkg.Make("D", scope: new[] { "other/x.cs" }),
            }
        );

        Assert.False(graph.IsValid);
        var overlaps = graph.Issues.Where(i => i.Code == PackageIssueCodes.ScopeOverlap).ToList();
        Assert.Single(overlaps);
        Assert.Contains("'B'", overlaps[0].Message);
        Assert.Contains("'D'", overlaps[0].Message);
    }

    [Fact]
    public void OverlapCanBeDowngradedToWarning()
    {
        var graph = PackageGraph.Build(
            new[]
            {
                Pkg.Make("A", scope: new[] { "src/**" }),
                Pkg.Make("B", scope: new[] { "src/a.cs" }),
            },
            rejectScopeOverlap: false
        );

        Assert.True(graph.IsValid);
        Assert.Contains(graph.Issues, i => i.Code == PackageIssueCodes.ScopeOverlap && !i.IsError);
    }

    [Fact]
    public void EmptyPlan_IsInvalid()
    {
        var graph = PackageGraph.Build(Array.Empty<WorkPackage>());
        Assert.False(graph.IsValid);
        Assert.Contains(graph.Issues, i => i.Code == PackageIssueCodes.NoPackages);
    }

    [Fact]
    public void PackagesFromDifferentPlans_AreRejected()
    {
        var graph = PackageGraph.Build(new[] { Pkg.Make("A"), Pkg.Make("B", plan: "004") });
        Assert.Contains(graph.Issues, i => i.Code == PackageIssueCodes.PlanMismatch);
    }

    [Fact]
    public void ReadOnlyPackagesWithoutScope_NeverOverlap()
    {
        var graph = PackageGraph.Build(
            new[]
            {
                Pkg.Make("R1", scope: Array.Empty<string>(), role: "reviewer"),
                Pkg.Make("R2", scope: Array.Empty<string>(), role: "reviewer"),
                Pkg.Make("A", scope: new[] { "**" }),
            }
        );

        Assert.True(graph.IsValid, string.Join("; ", graph.Issues));
    }
}

public class PackageScopesTests
{
    [Theory]
    [InlineData("src/**", "src/a.cs", true)]
    [InlineData("src/**", "tests/**", false)]
    [InlineData("**", "anything/at/all.txt", true)]
    [InlineData("src/Hrm.Domain/**", "src/Hrm.Application/**", false)]
    [InlineData("src/Hrm.*/**", "src/Hrm.Domain/Tasks/*.cs", true)]
    [InlineData("**/*.md", "docs/**", true)]
    [InlineData("**/*.md", "src/**/*.cs", false)]
    [InlineData("*.md", "src/**", false)]
    [InlineData("README.md", "README.md", true)]
    [InlineData("README.md", "readme.md", true)]
    [InlineData("docs/", "docs/a.md", true)]
    [InlineData("src/a?.cs", "src/ab.cs", true)]
    [InlineData("src/a?.cs", "src/abc.cs", false)]
    [InlineData("src/*Test.cs", "src/*Impl.cs", false)]
    [InlineData("src/Foo*.cs", "src/*Bar.cs", true)]
    [InlineData("./src/**", "src/x.cs", true)]
    public void Overlap(string a, string b, bool expected)
    {
        Assert.Equal(expected, PackageScopes.PatternsOverlap(a, b));
        Assert.Equal(expected, PackageScopes.PatternsOverlap(b, a));
    }

    [Fact]
    public void FirstOverlap_ReportsThePair()
    {
        var pair = PackageScopes.FirstOverlap(
            new[] { "docs/**", "src/a/**" },
            new[] { "tests/**", "src/a/b.cs" }
        );
        Assert.Equal(("src/a/**", "src/a/b.cs"), pair);
        Assert.Null(PackageScopes.FirstOverlap(new[] { "docs/**" }, new[] { "src/**" }));
        Assert.False(PackageScopes.Overlaps(Array.Empty<string>(), new[] { "**" }));
    }
}
