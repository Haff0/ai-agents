using System.Text.Json;
using Hrm.Application.Abstractions.MultiRepo;
using Hrm.Application.Features.Approvals;
using Hrm.Application.Features.MultiRepo;
using Hrm.Application.Features.Security;
using Hrm.Domain.Repositories;
using Hrm.Domain.Tenancy;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.MultiRepo;

public sealed class DeclarationAndArtifactTests
{
    private static readonly Guid Tenant = DefaultIds.TenantId;
    private static readonly Guid Project = DefaultIds.ProjectId;

    private static RepoTarget Target(
        string alias,
        string role = "dependent",
        params string[] dependencies
    ) => new(alias, MultiRepoTestRig.Url(alias), "main", role, dependencies);

    private static RepoTargetResolver Resolver(
        IEnumerable<RepoTarget> targets,
        bool enabled = true
    ) =>
        new(
            Options.Create(
                new MultiRepoPolicy
                {
                    Enabled = enabled,
                    Repositories = targets
                        .Select(t => new RepoBinding
                        {
                            TenantId = Tenant,
                            ProjectId = Project,
                            RepoUrl = t.RepoUrl,
                            TokenVariable = "HRM_" + t.Alias.ToUpperInvariant() + "_TOKEN",
                        })
                        .ToList(),
                }
            )
        );

    [Fact]
    public void Legacy_request_keeps_its_primary_without_requiring_feature_or_allowlist()
    {
        var target = Assert.Single(
            Resolver([], false)
                .Resolve(Tenant, Project, null, "https://github.com/legacy/repo", "dev")
        );
        Assert.Equal("main", target.Alias);
        Assert.Equal("primary", target.Role);
        Assert.Equal("dev", target.BaseBranch);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    public void One_to_five_repositories_are_ordered_by_dependencies(int count)
    {
        var targets = Enumerable
            .Range(0, count)
            .Select(i =>
                Target(
                    "repo" + i,
                    i == count - 1 ? "primary" : "dependent",
                    i == 0 ? [] : ["repo" + (i - 1)]
                )
            )
            .ToArray();
        var ordered = Resolver(targets)
            .Resolve(Tenant, Project, targets.Reverse().ToArray(), null, null);
        Assert.Equal(targets.Select(t => t.Alias), ordered.Select(t => t.Alias));
    }

    [Theory]
    [InlineData("disabled")]
    [InlineData("empty")]
    [InlineData("six")]
    [InlineData("duplicate")]
    [InlineData("cycle")]
    [InlineData("unknown")]
    [InlineData("two-primary")]
    [InlineData("no-primary")]
    [InlineData("bad-role")]
    [InlineData("bad-alias")]
    [InlineData("duplicate-url")]
    [InlineData("duplicate-dependency")]
    [InlineData("legacy-url")]
    [InlineData("legacy-branch")]
    [InlineData("other-tenant")]
    [InlineData("other-project")]
    [InlineData("outside-allowlist")]
    public void Invalid_or_unauthorized_declarations_are_rejected(string scenario)
    {
        RepoTarget[] allowed = [Target("lib"), Target("app", "primary", "lib")];
        var targets = allowed;
        string? legacyUrl = null,
            branch = null;
        var tenant = Tenant;
        var project = Project;
        switch (scenario)
        {
            case "empty":
                targets = [];
                break;
            case "six":
                targets = Enumerable
                    .Range(0, 6)
                    .Select(i => Target("repo" + i, i == 0 ? "primary" : "dependent"))
                    .ToArray();
                break;
            case "duplicate":
                targets = [allowed[0], allowed[1] with { Alias = "lib" }];
                break;
            case "cycle":
                targets = [allowed[0] with { DependsOn = ["app"] }, allowed[1]];
                break;
            case "unknown":
                targets = [allowed[0], allowed[1] with { DependsOn = ["missing"] }];
                break;
            case "two-primary":
                targets = [allowed[0] with { Role = "primary" }, allowed[1]];
                break;
            case "no-primary":
                targets = [allowed[0]];
                break;
            case "bad-role":
                targets = [allowed[0] with { Role = "admin" }, allowed[1]];
                break;
            case "bad-alias":
                targets = [allowed[0] with { Alias = "../lib" }, allowed[1]];
                break;
            case "duplicate-url":
                targets = [allowed[0], allowed[1] with { RepoUrl = allowed[0].RepoUrl }];
                break;
            case "duplicate-dependency":
                targets = [allowed[0], allowed[1] with { DependsOn = ["lib", "lib"] }];
                break;
            case "legacy-url":
                legacyUrl = allowed[0].RepoUrl;
                break;
            case "legacy-branch":
                branch = "main";
                break;
            case "other-tenant":
                tenant = Guid.NewGuid();
                break;
            case "other-project":
                project = Guid.NewGuid();
                break;
            case "outside-allowlist":
                targets =
                [
                    allowed[0],
                    allowed[1] with
                    {
                        RepoUrl = MultiRepoTestRig.Url("unbound"),
                    },
                ];
                break;
        }
        Assert.Throws<MultiRepoException>(() =>
            Resolver(allowed, scenario != "disabled")
                .Resolve(tenant, project, targets, legacyUrl, branch)
        );
    }

    [Theory]
    [InlineData("git@github.com:acme/lib")]
    [InlineData("https://user:secret@github.com/acme/lib")]
    [InlineData("https://github.com:444/acme/lib")]
    [InlineData("https://github.com/acme/lib?token=secret")]
    public void Noncanonical_credential_or_port_urls_cannot_enter_bound_targets(string url)
    {
        var declared = Target("lib", "primary") with { RepoUrl = url };
        Assert.ThrowsAny<Exception>(() =>
            Resolver([Target("lib", "primary")]).Resolve(Tenant, Project, [declared], null, null)
        );
    }

    [Fact]
    public void Bound_spelling_is_canonicalized_without_mutating_dependency_input()
    {
        var declared = Target("lib", "primary") with
        {
            RepoUrl = "https://github.com/ACME/LIB.git",
        };
        var result = Assert.Single(
            Resolver([Target("lib", "primary")]).Resolve(Tenant, Project, [declared], null, null)
        );
        Assert.Equal(MultiRepoTestRig.Url("lib"), result.RepoUrl);
    }

    [Theory]
    [InlineData("sh -c evil")]
    [InlineData("bash evil.sh")]
    [InlineData("/usr/bin/python test.py")]
    [InlineData("npm test\necho bad")]
    [InlineData("")]
    public void Unsafe_validation_executables_or_multiline_commands_are_rejected(string command) =>
        Assert.Throws<MultiRepoException>(() =>
            RepoVerificationContext.ValidateCommands([command])
        );

    [Theory]
    [InlineData("dotnet test")]
    [InlineData("npm test")]
    [InlineData("python -m pytest")]
    [InlineData("go test ./...")]
    [InlineData("cargo test")]
    public void Verification_argv_supports_repository_toolchains(string command) =>
        RepoVerificationContext.ValidateCommands([command]);

    [Fact]
    public void Context_excludes_function_bodies_and_unrelated_private_lines_and_stays_bounded()
    {
        var context = new CrossRepoContext(new DefaultOutputRedactor());
        var text = context.FromPatch(
            "lib",
            "diff --git a/src/a.cs b/src/a.cs\n+private string secret = \"PRIVATE\";\n+public string Name() => \"BODY\";\n"
                + string.Concat(
                    Enumerable.Repeat("+public interface " + new string('x', 300) + " {}\n", 100)
                )
        );
        Assert.Contains("Name()", text);
        Assert.DoesNotContain("BODY", text);
        Assert.DoesNotContain("PRIVATE", text);
        Assert.True(text.Length <= 4096);
        var rows = Enumerable
            .Range(0, 4)
            .Select(i =>
            {
                var row = WorkRequestRepo.Create(Tenant, Guid.NewGuid(), Target("repo" + i));
                row.Begin();
                row.Accept(new string('a', 40), "patch", new string('x', 4096), false);
                return row;
            })
            .ToArray();
        Assert.True(
            context.ForDependencies(rows, rows.Select(r => r.Alias).ToArray()).Length <= 12000
        );
    }

    [Theory]
    [InlineData("patch")]
    [InlineData("repoUrl")]
    [InlineData("base")]
    [InlineData("commands")]
    [InlineData("alias")]
    public void Approval_identity_detects_changes_in_nonprimary_repo(string field)
    {
        var first = new MultiRepoDiff(
            "first",
            MultiRepoTestRig.Url("first"),
            "main",
            new string('a', 40),
            "patch A",
            ["**"],
            ["npm test"]
        );
        var second = first with
        {
            Alias = "second",
            RepoUrl = MultiRepoTestRig.Url("second"),
            Patch = "patch B",
        };
        var batch = new DiffApprovalPayload(first.BaseCommit, first.Patch, "batch")
        {
            RepoDiffs = [first, second],
        };
        var changed = field switch
        {
            "patch" => second with { Patch = "other" },
            "repoUrl" => second with { RepoUrl = MultiRepoTestRig.Url("third") },
            "base" => second with { BaseCommit = new string('b', 40) },
            "commands" => second with { ValidationCommands = ["npm run other"] },
            _ => second with { Alias = "third" },
        };
        Assert.False(batch.SameArtifact(batch with { RepoDiffs = [first, changed] }));
        Assert.False(batch.SameArtifact(batch with { RepoDiffs = null }));
        Assert.True(
            batch.SameArtifact(
                JsonSerializer.Deserialize<DiffApprovalPayload>(JsonSerializer.Serialize(batch))!
            )
        );
    }

    [Theory]
    [InlineData("open", "open", "AllOpen")]
    [InlineData("merged", "open", "PartiallyMerged")]
    [InlineData("merged", "merged", "Merged")]
    [InlineData("closed", "open", "PartiallyClosed")]
    public void Aggregate_state_reflects_all_linked_PRs(string a, string b, string expected)
    {
        var set = new LinkedPullRequestSet(
            Guid.NewGuid(),
            [new("a", "url", "pr", 1, a), new("b", "url", "pr", 2, b)],
            2
        );
        Assert.Equal(expected, set.State);
        Assert.Equal("Incomplete", (set with { Expected = 3 }).State);
        Assert.Equal("NoPullRequests", (set with { Expected = 0 }).State);
    }

    [Fact]
    public void Readonly_and_pinned_base_cannot_be_promoted_to_writable_or_swapped()
    {
        var row = WorkRequestRepo.Create(Tenant, Guid.NewGuid(), Target("ref", "readonly"));
        row.Pin(new string('a', 40), "[]");
        row.Begin();
        Assert.Throws<InvalidOperationException>(() =>
            row.Accept(new string('a', 40), "patch", "ctx", false)
        );
        Assert.Throws<InvalidOperationException>(() =>
            row.Accept(new string('b', 40), null, "ctx", true)
        );
        row.Accept(new string('a', 40), null, "ctx", true);
        Assert.Throws<InvalidOperationException>(() => row.Link("pr", 1, "open"));
    }
}
