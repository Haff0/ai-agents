using System.Diagnostics;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Plans;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Features.Dispatch;
using Hrm.Application.Features.Plans;
using Hrm.Domain.Plans;
using Hrm.Infrastructure.Plans;
using Hrm.Tests.Routing;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Plans;

/// <summary>Plan 055 phase 2–4: nguồn plan, chia việc bằng luật và kiểm DAG nâng cao.</summary>
public sealed class PlanDecompositionTests
{
    private sealed class FakeReader(string content, string commit = "c0ffee") : IPlanFileReader
    {
        public string? LastPath;

        public Task<(string Content, string Commit)> ReadAsync(
            string repoUrl,
            string gitRef,
            string relativePath,
            CancellationToken ct
        )
        {
            LastPath = relativePath;
            return Task.FromResult((content, commit));
        }
    }

    private static string PlanFile(string name) =>
        File.ReadAllText(
            Directory
                .GetFiles(
                    Path.Combine(RepoRoot.Path(), "documentation", "plans"),
                    name + ".md",
                    SearchOption.AllDirectories
                )
                .Single(f => Path.GetFileName(Path.GetDirectoryName(f)) == name)
        );

    private static async Task<PlanDocument> Load(string name, bool allowUnapproved = true) =>
        await new PlanSource(new FakeReader(PlanFile(name))).LoadAsync(
            new PlanSourceRequest(
                PlanSourceKind.Repo,
                "https://example.com/r.git",
                "main",
                $"documentation/plans/{name}/{name}.md",
                AllowUnapproved: allowUnapproved
            ),
            CancellationToken.None
        );

    private static WorkPackage Pkg(
        string id,
        string[] scope,
        string[]? deps = null,
        string role = "implementer",
        string? tier = "T1",
        string body = "# x"
    ) => new(id, "p", "t " + id, role, tier, null, deps ?? [], scope, [], $"ai/p/{id}", 15, body);

    // ---------- Phase 2

    [Theory]
    [InlineData("../secret.md")]
    [InlineData("documentation/plans/../../etc/passwd")]
    [InlineData("/etc/passwd")]
    [InlineData("documentation\\plans\\001.md")]
    [InlineData("src/Program.cs")]
    [InlineData("documentation/plans/sub/001.md")]
    [InlineData("documentation/plans/001-a/001-b.md")]
    [InlineData("documentation/plans/001-a/sub/001-a.md")]
    [InlineData("documentation/plans/other-group/001-a/001-a.md")]
    [InlineData("documentation/plans/not-done/sub/001-a/001-a.md")]
    [InlineData("documentation/plans/001.txt")]
    public async Task Paths_outside_the_plans_folder_are_rejected(string path)
    {
        var source = new PlanSource(new FakeReader("x"));
        var ex = await Assert.ThrowsAsync<PlanSourceException>(() =>
            source.LoadAsync(
                new PlanSourceRequest(PlanSourceKind.Repo, "https://e.com/r.git", null, path),
                CancellationToken.None
            )
        );
        Assert.Equal(PlanSourceCodes.InvalidPath, ex.Code);
    }

    [Theory]
    [InlineData("documentation/plans/001-x/001-x.md")]
    [InlineData("documentation/plans/001-x.md")]
    [InlineData("documentation/plans/done-verified/001-x/001-x.md")]
    [InlineData("documentation/plans/done-unverified/001-x/001-x.md")]
    [InlineData("documentation/plans/not-done/001-x/001-x.md")]
    public async Task Plan_folder_and_flat_paths_are_accepted(string path)
    {
        const string text = "# T\n\n- **Trạng thái:** approved — x\n";
        var source = new PlanSource(new FakeReader(text));
        var doc = await source.LoadAsync(
            new PlanSourceRequest(PlanSourceKind.Repo, "https://e.com/r.git", null, path),
            CancellationToken.None
        );
        Assert.Equal("001-x", doc.PlanId);
    }

    [Fact]
    public async Task Draft_plan_is_rejected_unless_explicitly_allowed()
    {
        const string text = "# T\n\n- **Trạng thái:** draft — x\n";
        var source = new PlanSource(new FakeReader(text));
        var req = new PlanSourceRequest(
            PlanSourceKind.Repo,
            "https://e.com/r.git",
            null,
            "documentation/plans/001-x.md"
        );
        var ex = await Assert.ThrowsAsync<PlanSourceException>(() =>
            source.LoadAsync(req, CancellationToken.None)
        );
        Assert.Equal(PlanSourceCodes.NotApproved, ex.Code);
        var ok = await source.LoadAsync(
            req with
            {
                AllowUnapproved = true,
            },
            CancellationToken.None
        );
        Assert.Equal("draft", ok.Status);
        Assert.Equal("c0ffee", ok.Ref);
        Assert.Equal("001-x", ok.PlanId);
    }

    [Fact]
    public async Task Abandoned_plan_is_never_accepted()
    {
        var source = new PlanSource(new FakeReader("# T\n- **Trạng thái:** abandoned\n"));
        await Assert.ThrowsAsync<PlanSourceException>(() =>
            source.LoadAsync(
                new PlanSourceRequest(
                    PlanSourceKind.Content,
                    PlanId: "x",
                    Content: "# T\n- **Trạng thái:** abandoned\n",
                    AllowUnapproved: true
                ),
                CancellationToken.None
            )
        );
    }

    [Fact]
    public async Task Hash_is_stable_across_line_endings_and_secrets_are_masked()
    {
        const string token = "ghp_abcdefghijklmnopqrstuvwxyz0123456789";
        var lf = $"# T\n- **Trạng thái:** approved\nkey {token}\n";
        var crlf = lf.Replace("\n", "\r\n");
        var a = await new PlanSource(new FakeReader(lf)).LoadAsync(
            new PlanSourceRequest(PlanSourceKind.Content, PlanId: "x", Content: lf),
            CancellationToken.None
        );
        var b = await new PlanSource(new FakeReader(crlf)).LoadAsync(
            new PlanSourceRequest(PlanSourceKind.Content, PlanId: "x", Content: crlf),
            CancellationToken.None
        );
        Assert.Equal(a.Hash, b.Hash);
        Assert.DoesNotContain(token, a.Content);
    }

    [Fact]
    public async Task Oversized_content_is_rejected()
    {
        var big = "# T\n- **Trạng thái:** approved\n" + new string('x', PlanSource.MaxBytes);
        var ex = await Assert.ThrowsAsync<PlanSourceException>(() =>
            new PlanSource(new FakeReader("")).LoadAsync(
                new PlanSourceRequest(PlanSourceKind.Content, PlanId: "x", Content: big),
                CancellationToken.None
            )
        );
        Assert.Equal(PlanSourceCodes.TooLarge, ex.Code);
    }

    [Fact]
    public async Task Git_reader_reads_the_pinned_commit_from_a_temporary_repo()
    {
        var dir = Path.Combine(Path.GetTempPath(), "plan55-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "documentation", "plans"));
        try
        {
            var file = Path.Combine(dir, "documentation", "plans", "001-x.md");
            File.WriteAllText(file, "# One\n- **Trạng thái:** approved\nv1\n");
            Git(dir, "init", "-q", "-b", "main");
            Git(dir, "add", "-A");
            Git(dir, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "one");
            var first = Git(dir, "rev-parse", "HEAD").Trim();
            File.WriteAllText(file, "# Two\n- **Trạng thái:** approved\nv2\n");
            Git(dir, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-am", "two");

            var reader = new GitPlanFileReader(
                Options.Create(new Hrm.Application.Abstractions.Workspace.WorkspaceOptions())
            );
            var (content, commit) = await reader.ReadAsync(
                dir,
                first,
                "documentation/plans/001-x.md",
                CancellationToken.None
            );
            Assert.Contains("v1", content);
            Assert.Equal(first, commit);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                reader.ReadAsync(
                    dir,
                    "--upload-pack=x",
                    "documentation/plans/001-x.md",
                    CancellationToken.None
                )
            );
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                reader.ReadAsync(
                    dir,
                    first,
                    "documentation/plans/missing.md",
                    CancellationToken.None
                )
            );
        }
        finally
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(dir, true);
        }
    }

    private static string Git(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = dir,
            RedirectStandardOutput = true,
        };
        foreach (var a in args)
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
        return output;
    }

    // ---------- Phase 3

    [Theory]
    [InlineData("055-director-plan-run-orchestration")]
    [InlineData("016-database-migrations")]
    [InlineData("018-data-retention-and-operations")]
    [InlineData("038-api-contract-and-versioning")]
    public async Task Real_plans_decompose_into_one_valid_package_per_phase(string name)
    {
        var plan = await Load(name);
        var result = new RuleBasedDecomposer().Decompose(plan);

        Assert.True(result.Ok, string.Join("; ", result.Issues.Where(i => i.IsError)));
        var phases = PlanDocumentParser.Parse(plan.PlanId, plan.Content).Phases;
        Assert.Equal(phases.Count, result.Packages.Count);
        Assert.All(result.Packages, p => Assert.NotEmpty(p.FilesScope));
        Assert.All(result.Packages, p => Assert.Equal($"ai/{plan.PlanId}/{p.Id}", p.Branch));

        // Đầu ra phải đọc lại được bằng đúng parser/loader của đường file-based.
        var dir = Path.Combine(Path.GetTempPath(), "plan55-pk-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            foreach (var p in result.Packages)
                File.WriteAllText(
                    Path.Combine(dir, WorkPackageWriter.FileName(p)),
                    WorkPackageWriter.Render(p)
                );
            var load = WorkPackageLoader.LoadDirectory(dir, plan.PlanId);
            Assert.True(load.Ok, string.Join("; ", load.Issues));
            Assert.Equal(
                result
                    .Packages.OrderBy(p => p.Id)
                    .Select(p =>
                        (p.Id, string.Join(",", p.DependsOn), string.Join(",", p.FilesScope))
                    ),
                load.Packages.OrderBy(p => p.Id)
                    .Select(p =>
                        (p.Id, string.Join(",", p.DependsOn), string.Join(",", p.FilesScope))
                    )
            );
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task Decomposition_is_deterministic()
    {
        var plan = await Load("055-director-plan-run-orchestration");
        var a = PlanDagJson.Serialize(new RuleBasedDecomposer().Decompose(plan).Packages);
        var b = PlanDagJson.Serialize(new RuleBasedDecomposer().Decompose(plan).Packages);
        Assert.Equal(a, b);
    }

    [Fact]
    public async Task Phase_table_dependencies_are_honoured()
    {
        var plan = await Load("055-director-plan-run-orchestration");
        var packages = new RuleBasedDecomposer().Decompose(plan).Packages.ToDictionary(p => p.Id);
        Assert.Empty(packages["055-00"].DependsOn);
        Assert.Contains("055-04", packages["055-05"].DependsOn);
        Assert.Contains("055-08", packages["055-09"].DependsOn);
        Assert.Equal(16, packages["055-16"].DependsOn.Count(d => d != "055-16") >= 15 ? 16 : 0);
    }

    [Fact]
    public async Task Plans_without_a_files_section_are_reported_not_guessed()
    {
        var plan = await Load("009-web-dashboard");
        var result = new RuleBasedDecomposer().Decompose(plan);
        Assert.False(result.Ok);
        Assert.Contains(result.Issues, i => i.IsError && i.Code == PackageIssueCodes.MissingField);
    }

    [Fact]
    public void Unrecognisable_file_section_is_an_error()
    {
        const string md = """
            # P
            - **Trạng thái:** approved

            ### Phase 1 — A
            - **Việc:** làm
            - **File/Project đụng tới:** một vài file
            - **Kiểm chứng:** test
            - **Độ phức tạp ước tính:** 2
            """;
        var plan = new PlanDocument(
            "001-x",
            "P",
            "approved",
            md,
            "h",
            PlanSourceKind.Content,
            null
        );
        var result = new RuleBasedDecomposer().Decompose(plan);
        Assert.Contains(result.Issues, i => i.IsError && i.Code == PackageIssueCodes.InvalidField);
    }

    [Fact]
    public void Overlapping_parallel_phases_get_a_serialising_dependency()
    {
        const string md = """
            # P
            | Phase | Tên | Cần xong trước |
            |---|---|---|
            | 1 | A | — |
            | 2 | B | 1 |
            | 3 | C | 1 |

            ### Phase 1 — A
            - **Việc:** a
            - **File/Project đụng tới:** `Hrm.Domain/X/*`
            - **Kiểm chứng:** t
            - **Độ phức tạp ước tính:** 2
            ### Phase 2 — B
            - **Việc:** b
            - **File/Project đụng tới:** `tests/Shared/*`
            - **Kiểm chứng:** t
            - **Độ phức tạp ước tính:** 3
            ### Phase 3 — C
            - **Việc:** c
            - **File/Project đụng tới:** `tests/Shared/*`
            - **Kiểm chứng:** t
            - **Độ phức tạp ước tính:** 4
            """;
        var plan = new PlanDocument(
            "007-x",
            "P",
            "approved",
            md,
            "h",
            PlanSourceKind.Content,
            null
        );
        var result = new RuleBasedDecomposer().Decompose(plan);
        Assert.True(result.Ok, string.Join("; ", result.Issues));
        Assert.Contains("007-02", result.Packages.Single(p => p.Id == "007-03").DependsOn);
        Assert.Contains(result.Issues, i => i.Code == "DEPENDENCY_ADDED");
        Assert.Equal(["T1", "T2", "T3"], result.Packages.Select(p => p.Tier));
    }

    [Theory]
    [InlineData("`Hrm.Domain/Plans/*`", "src/Hrm.Domain/Plans/**")]
    [InlineData("`tests/Hrm.Tests`", "tests/Hrm.Tests/**")]
    [InlineData(
        "`documentation/ai-execution/dispatch.md`",
        "documentation/ai-execution/dispatch.md"
    )]
    [InlineData("`evals/cases/decompose-*`", "evals/cases/decompose-*")]
    [InlineData("`dotnet build`", null)]
    [InlineData("`PackageIssue`", null)]
    [InlineData("`../escape/x`", null)]
    public void Scope_tokens_are_normalised(string text, string? expected)
    {
        var globs = ScopeTokens.Extract(text);
        Assert.Equal(expected is null ? [] : new[] { expected }, globs);
    }

    [Fact]
    public void Braces_expand_into_separate_globs()
    {
        var globs = ScopeTokens.Extract(
            "`Hrm.Infrastructure/Persistence/{Configurations,Migrations}`"
        );
        Assert.Equal(
            [
                "src/Hrm.Infrastructure/Persistence/Configurations/**",
                "src/Hrm.Infrastructure/Persistence/Migrations/**",
            ],
            globs
        );
    }

    // ---------- Phase 4

    [Fact]
    public void Dag_with_no_problems_has_no_issues()
    {
        var v = DagValidator.Validate([
            Pkg("A", ["src/Hrm.Domain/Plans/**"]),
            Pkg("B", ["src/Hrm.Application/Features/Plans/**"], ["A"]),
        ]);
        Assert.Empty(v.Issues);
        Assert.False(v.HasErrors);
    }

    [Fact]
    public void Parallel_overlap_and_cycles_are_errors()
    {
        var overlap = DagValidator.Validate([Pkg("A", ["src/X/**"]), Pkg("B", ["src/X/Y/**"])]);
        Assert.Contains(overlap.Issues, i => i.Code == PackageIssueCodes.ScopeOverlap && i.IsError);
        var cycle = DagValidator.Validate([
            Pkg("A", ["a/x/**"], ["B"]),
            Pkg("B", ["b/x/**"], ["A"]),
        ]);
        Assert.Contains(cycle.Issues, i => i.Code == PackageIssueCodes.Cycle);
    }

    [Fact]
    public void Migration_package_is_forced_to_T3()
    {
        var v = DagValidator.Validate([
            Pkg("A", ["src/Hrm.Infrastructure/Persistence/Migrations/**"], tier: "T1"),
        ]);
        Assert.Equal("T3", v.Packages[0].Tier);
        Assert.Contains(v.Issues, i => i.Code == DagIssueCodes.SensitiveArea);
        Assert.Contains(v.Issues, i => i.Code == DagIssueCodes.TierRaised);
    }

    [Fact]
    public void Sensitive_package_without_a_tier_gets_T3_and_stays_a_reviewed_role()
    {
        var v = DagValidator.Validate([Pkg("A", [".github/workflows/ci.yml"], tier: null)]);
        Assert.Equal("T3", v.Packages[0].Tier);
        Assert.True(PackageRoles.RequiresReview(v.Packages[0].Role));
    }

    [Fact]
    public void Read_only_roles_are_not_raised_by_sensitive_scope()
    {
        var v = DagValidator.Validate([Pkg("R", [], role: "reviewer", tier: "T1", body: "# x")]);
        Assert.Equal("T1", v.Packages[0].Tier);
    }

    [Theory]
    [InlineData("**", true)]
    [InlineData("*", true)]
    [InlineData("src/**", false)]
    public void Broad_scope_is_flagged(string pattern, bool isError)
    {
        var v = DagValidator.Validate([Pkg("A", [pattern])]);
        Assert.Contains(v.Issues, i => i.Code == DagIssueCodes.BroadScope && i.IsError == isError);
    }

    [Fact]
    public void Large_packages_are_flagged_for_splitting()
    {
        var scope = Enumerable.Range(0, 11).Select(i => $"src/Hrm.Domain/F{i}.cs").ToArray();
        Assert.Contains(
            DagValidator.Validate([Pkg("A", scope)]).Issues,
            i => i.Code == DagIssueCodes.SplitSuggested
        );
        Assert.Contains(
            DagValidator.Validate([Pkg("B", ["src/A/x.cs", "src/B/x.cs", "src/C/x.cs"])]).Issues,
            i => i.Code == DagIssueCodes.SplitSuggested
        );
    }

    [Fact]
    public void Missing_ordering_between_reader_and_writer_is_flagged()
    {
        var v = DagValidator.Validate([
            Pkg("A", ["src/Hrm.Domain/**"]),
            Pkg("B", ["src/Hrm.Api/**"], body: "# Việc\nĐọc `src/Hrm.Domain/Plans/PlanRun.cs`"),
        ]);
        Assert.Contains(
            v.Issues,
            i => i.Code == DagIssueCodes.MissingDependency && i.PackageId == "B"
        );
        Assert.Contains(v.Issues, i => i.Code == DagIssueCodes.ReadScopeMissing);
    }

    [Fact]
    public void Router_floor_and_index_are_respected()
    {
        var v = DagValidator.Validate(
            [Pkg("A", ["src/Hrm.Domain/a.cs"], tier: "T0") with { ReadScope = ["src/missing.cs"] }],
            new DagValidatorOptions(PathExists: _ => false, RouterFloor: _ => ModelTier.T2)
        );
        Assert.Equal("T2", v.Packages[0].Tier);
        Assert.Contains(v.Issues, i => i.Code == DagIssueCodes.UnknownPath);
    }

    [Fact]
    public void Validation_is_deterministic()
    {
        WorkPackage[] set =
        [
            Pkg("A", ["src/Hrm.Infrastructure/Persistence/Migrations/**"]),
            Pkg("B", ["**"]),
        ];
        var one = string.Join("|", DagValidator.Validate(set).Issues);
        var two = string.Join("|", DagValidator.Validate(set).Issues);
        Assert.Equal(one, two);
    }
}
