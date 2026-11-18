using Hrm.Application.Features.Dispatch;
using Hrm.Tests.Routing;

namespace Hrm.Tests.Dispatch;

public class WorkPackageParserTests
{
    [Fact]
    public void RepoTemplate_Parses()
    {
        // director/work-package-template.md là hợp đồng với Director: parser phải đọc đúng bản mẫu đang commit.
        var path = Path.Combine(RepoRoot.Path(), "director", "work-package-template.md");
        var result = WorkPackageParser.Parse(
            File.ReadAllText(path),
            "work-package-template.md",
            expectedPlan: "001"
        );

        Assert.True(result.Ok, string.Join("; ", result.Issues));
        var package = result.Package!;
        Assert.Equal("PKG-001", package.Id);
        Assert.Equal("001", package.PlanId);
        Assert.Equal("implementer", package.Role);
        Assert.Equal("T2", package.Tier);
        Assert.Equal("triage", package.RoutingSource);
        Assert.Equal("claude", package.Cli);
        Assert.Empty(package.DependsOn);
        Assert.Equal(new[] { "src/Hrm.Domain/**" }, package.FilesScope);
        Assert.Equal(new[] { "src/Hrm.Application/Abstractions/**" }, package.ReadScope);
        Assert.Equal("ai/001/PKG-001", package.Branch);
        Assert.Equal(15, package.TimeoutMinutes);
        Assert.Contains("# Mục tiêu", package.Body);
    }

    [Fact]
    public void Valid_ParsesAllFields_AndDefaultsBranch()
    {
        var text = """
            ---
            id: PKG-2
            plan: 003
            title: "Thêm lớp: scheduler"   # chú thích
            role: cli-runner-dev
            tier: T3
            routing_source: manual
            cli: codex
            depends_on: [PKG-1, "PKG-0"]
            files_scope:
              - src/Hrm.Worker/**
              - ./tests\Hrm.Tests\Dispatch\**
            read_scope: []
            timeout_minutes: 30
            ---
            # Mục tiêu
            Nội dung
            """;

        var result = WorkPackageParser.Parse(text, "pkg-2.md", "003");

        Assert.True(result.Ok, string.Join("; ", result.Issues));
        var p = result.Package!;
        Assert.Equal("Thêm lớp: scheduler", p.Title);
        Assert.Equal("T3", p.Tier);
        Assert.Equal("manual", p.RoutingSource);
        Assert.Equal(new[] { "PKG-1", "PKG-0" }, p.DependsOn);
        Assert.Equal(new[] { "src/Hrm.Worker/**", "tests/Hrm.Tests/Dispatch/**" }, p.FilesScope);
        Assert.Equal("ai/003/PKG-2", p.Branch);
        Assert.Equal(30, p.TimeoutMinutes);
        Assert.StartsWith("# Mục tiêu", p.Body);
    }

    [Fact]
    public void CrLfAndBom_AreAccepted()
    {
        var text = "\uFEFF" + Pkg_Text().Replace("\n", "\r\n");
        var result = WorkPackageParser.Parse(text, "a.md", "003");
        Assert.True(result.Ok, string.Join("; ", result.Issues));
    }

    private static string Pkg_Text() => Pkg.FrontMatter();

    [Fact]
    public void MissingFrontMatter_IsError()
    {
        var result = WorkPackageParser.Parse("# chỉ có thân", "a.md");
        Assert.Null(result.Package);
        Assert.Contains(result.Issues, i => i.Code == PackageIssueCodes.FrontMatter);
    }

    [Fact]
    public void UnterminatedFrontMatter_IsError()
    {
        var result = WorkPackageParser.Parse("---\nid: PKG-1\nplan: 003\n", "a.md");
        Assert.Contains(result.Issues, i => i.Code == PackageIssueCodes.FrontMatter);
    }

    [Theory]
    [InlineData("id", "Thiếu 'id'")]
    [InlineData("plan", "Thiếu 'plan'")]
    [InlineData("title", "Thiếu 'title'")]
    [InlineData("role", "Thiếu 'role'")]
    public void MissingRequiredField_IsError(string field, string expected)
    {
        var lines = Pkg.FrontMatter()
            .Split('\n')
            .Where(l => !l.StartsWith(field + ":", StringComparison.Ordinal));
        var result = WorkPackageParser.Parse(string.Join('\n', lines), "a.md");

        Assert.Null(result.Package);
        Assert.Contains(
            result.Issues,
            i => i.Code == PackageIssueCodes.MissingField && i.Message.Contains(expected)
        );
    }

    [Fact]
    public void ImplementerWithoutScope_IsError_ButReadOnlyRoleMayHaveNone()
    {
        var none = Pkg.FrontMatter(scopeBlock: "files_scope: []");
        Assert.Contains(
            WorkPackageParser.Parse(none, "a.md").Issues,
            i => i.Code == PackageIssueCodes.MissingField && i.Message.Contains("files_scope")
        );

        var reviewer = Pkg.FrontMatter(role: "reviewer", scopeBlock: "files_scope: []");
        Assert.True(WorkPackageParser.Parse(reviewer, "a.md").Ok);
    }

    [Theory]
    [InlineData("tier: T9")]
    [InlineData("tier: 3")]
    [InlineData("routing_source: guess")]
    [InlineData("cli: Claude Code")]
    [InlineData("timeout_minutes: 0")]
    [InlineData("timeout_minutes: 999")]
    [InlineData("timeout_minutes: abc")]
    [InlineData("depends_on: [bad id]")]
    [InlineData("branch: ai/003/other")]
    public void InvalidValues_AreErrors(string extra)
    {
        var result = WorkPackageParser.Parse(Pkg.FrontMatter(extra: extra), "a.md", "003");
        Assert.Null(result.Package);
        Assert.Contains(result.Issues, i => i.IsError);
    }

    [Fact]
    public void TierBelowRoleMinimum_IsError()
    {
        var result = WorkPackageParser.Parse(
            Pkg.FrontMatter(role: "integrator", extra: "tier: T2"),
            "a.md"
        );
        Assert.Contains(result.Issues, i => i.Code == PackageIssueCodes.TierBelowRole);
    }

    [Fact]
    public void PlanMismatchWithDirectory_IsError()
    {
        var result = WorkPackageParser.Parse(
            Pkg.FrontMatter(plan: "004"),
            "a.md",
            expectedPlan: "003"
        );
        Assert.Contains(result.Issues, i => i.Code == PackageIssueCodes.PlanMismatch);
    }

    [Theory]
    [InlineData("  - /etc/passwd")]
    [InlineData("  - C:/Windows/**")]
    [InlineData("  - ../outside/**")]
    [InlineData("  - src/../../x")]
    public void UnsafeScopeGlobs_AreErrors(string item)
    {
        var result = WorkPackageParser.Parse(
            Pkg.FrontMatter(scopeBlock: "files_scope:\n" + item),
            "a.md"
        );
        Assert.Null(result.Package);
        Assert.Contains(result.Issues, i => i.Code == PackageIssueCodes.InvalidField);
    }

    [Fact]
    public void EmptyBody_IsError()
    {
        var result = WorkPackageParser.Parse(Pkg.FrontMatter(body: "   \n"), "a.md");
        Assert.Contains(
            result.Issues,
            i => i.Code == PackageIssueCodes.MissingField && i.Message.Contains("Thân")
        );
    }

    [Fact]
    public void UnsupportedYaml_IsReportedNotGuessed()
    {
        var nested = Pkg.FrontMatter(extra: "extra:\n  nested: value");
        Assert.Contains(
            WorkPackageParser.Parse(nested, "a.md").Issues,
            i => i.Code == PackageIssueCodes.Yaml
        );

        var multiline = Pkg.FrontMatter(extra: "summary: |");
        Assert.Contains(
            WorkPackageParser.Parse(multiline, "a.md").Issues,
            i => i.Code == PackageIssueCodes.Yaml
        );
    }

    [Fact]
    public void UnknownKey_IsOnlyAWarning()
    {
        var result = WorkPackageParser.Parse(Pkg.FrontMatter(extra: "owner: alice"), "a.md");
        Assert.True(result.Ok);
        Assert.Contains(result.Issues, i => i.Code == PackageIssueCodes.UnknownField && !i.IsError);
    }

    [Fact]
    public void DuplicateKey_IsError()
    {
        var result = WorkPackageParser.Parse(Pkg.FrontMatter(extra: "title: Another"), "a.md");
        Assert.Contains(result.Issues, i => i.Code == PackageIssueCodes.DuplicateField);
    }

    [Fact]
    public void HashInsideValue_IsNotAComment()
    {
        var result = WorkPackageParser.Parse(Pkg.FrontMatter(title: "Hỗ trợ C# 12 #1"), "a.md");
        // " #1" là chú thích theo YAML: phần sau bị bỏ, còn "C#" thì giữ.
        Assert.Equal("Hỗ trợ C# 12", result.Package!.Title);
    }
}
