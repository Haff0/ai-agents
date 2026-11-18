using System.Text.Json;
using Hrm.Application.Abstractions.Plans;
using Hrm.Application.Features.Plans;
using Hrm.Application.Features.Prompts;
using Hrm.Domain.Plans;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Plans;

/// <summary>Plan 055 phase 5: tinh chỉnh bằng LLM text-only; đầu ra không tin cậy luôn qua bộ kiểm.</summary>
public sealed class LlmRefinerTests
{
    private const string Token = "ghp_abcdefghijklmnopqrstuvwxyz0123456789";

    private sealed class FakeModel(params DagRefineReply[] replies) : IDagRefinerModel
    {
        private int _i;
        public readonly List<string> Prompts = [];

        public Task<DagRefineReply> CompleteAsync(string prompt, CancellationToken ct)
        {
            Prompts.Add(prompt);
            return Task.FromResult(replies[Math.Min(_i++, replies.Length - 1)]);
        }
    }

    private static PlanDocument Plan(string extra = "") =>
        new(
            "007-x",
            "T",
            "approved",
            $"""
            # T
            - **Trạng thái:** approved
            {extra}

            ### Phase 1 — A
            - **Việc:** a
            - **File/Project đụng tới:** `Hrm.Domain/X/*`
            - **Kiểm chứng:** t
            - **Độ phức tạp ước tính:** 2
            ### Phase 2 — B
            - **Việc:** b
            - **File/Project đụng tới:** `Hrm.Infrastructure/Persistence/Migrations/*`
            - **Kiểm chứng:** t
            - **Độ phức tạp ước tính:** 4
            """,
            "h",
            PlanSourceKind.Content,
            null
        );

    private static LlmDecomposerRefiner Refiner(
        IDagRefinerModel? model,
        bool enabled = true,
        decimal cap = 0.05m,
        int rounds = 1
    ) =>
        new(
            model,
            AgentPrompts.Default,
            Options.Create(
                new DagRefineOptions
                {
                    Enabled = enabled,
                    MaxCostUsd = cap,
                    MaxRounds = rounds,
                }
            )
        );

    private static string Json(params object[] packages) =>
        JsonSerializer.Serialize(new { packages });

    private static object Pkg(
        string id,
        string[] scope,
        string[]? deps = null,
        string? tier = "T3"
    ) =>
        new
        {
            id,
            title = "t " + id,
            depends_on = deps ?? [],
            files_scope = scope,
            tier,
        };

    [Fact]
    public async Task Disabled_never_calls_the_model()
    {
        var model = new FakeModel(new DagRefineReply("{}", 0m));
        var plan = Plan();
        var rules = new RuleBasedDecomposer().Decompose(plan);
        var result = await Refiner(model, enabled: false).RefineAsync(plan, rules, default);
        Assert.Empty(model.Prompts);
        Assert.Equal(PlanDagOrigin.Rules, result.Origin);
        Assert.Equal(rules.Packages, result.Packages);
    }

    [Fact]
    public async Task Valid_proposal_is_accepted_validated_and_diffed()
    {
        var plan = Plan();
        var rules = new RuleBasedDecomposer().Decompose(plan);
        var reply = Json(
            Pkg("007-01", ["src/Hrm.Domain/X/**"], tier: "T1"),
            Pkg("007-02", ["src/Hrm.Infrastructure/Persistence/Migrations/**"], ["007-01"], "T3")
        );
        var result = await Refiner(new FakeModel(new DagRefineReply(reply, 0.01m)))
            .RefineAsync(plan, rules, default);

        Assert.Equal(PlanDagOrigin.Llm, result.Origin);
        Assert.Equal(2, result.Packages.Count);
        Assert.Equal(0.01m, result.CostUsd);
        Assert.All(result.Packages, p => Assert.Equal("implementer", p.Role));
        Assert.All(result.Packages, p => Assert.Equal($"ai/007-x/{p.Id}", p.Branch));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"packages\":[]}")]
    [InlineData("{\"packages\":[{\"id\":\"007-01\",\"title\":\"x\",\"role\":\"integrator\"}]}")]
    [InlineData("{\"packages\":[{\"id\":\"007-01\",\"title\":\"x\"}],\"extra\":1}")]
    public async Task Schema_violations_fall_back_to_the_rule_dag(string reply)
    {
        var plan = Plan();
        var rules = new RuleBasedDecomposer().Decompose(plan);
        var result = await Refiner(new FakeModel(new DagRefineReply(reply, 0m)))
            .RefineAsync(plan, rules, default);
        Assert.Equal(PlanDagOrigin.Rules, result.Origin);
        Assert.Equal(rules.Packages, result.Packages);
        Assert.Contains(result.Issues, i => i.Code == "LLM_REJECTED");
    }

    [Fact]
    public async Task Scope_outside_the_draft_dag_is_rejected()
    {
        var plan = Plan();
        var rules = new RuleBasedDecomposer().Decompose(plan);
        var reply = Json(
            Pkg("007-01", ["src/Hrm.Domain/X/**", "src/Hrm.Api/Secrets/**"]),
            Pkg("007-02", ["src/Hrm.Infrastructure/Persistence/Migrations/**"], ["007-01"])
        );
        var result = await Refiner(new FakeModel(new DagRefineReply(reply, 0m)))
            .RefineAsync(plan, rules, default);
        Assert.Equal(PlanDagOrigin.Rules, result.Origin);
    }

    [Fact]
    public async Task Overlapping_scopes_and_broad_scopes_are_rejected()
    {
        var plan = Plan();
        var rules = new RuleBasedDecomposer().Decompose(plan);
        var overlap = Json(
            Pkg("A1", ["src/Hrm.Domain/X/**"]),
            Pkg("A2", ["src/Hrm.Domain/X/**"]),
            Pkg("A3", ["src/Hrm.Infrastructure/Persistence/Migrations/**"], ["A1", "A2"])
        );
        var broad = Json(Pkg("A1", ["**"]));
        foreach (var reply in new[] { overlap, broad })
        {
            var result = await Refiner(new FakeModel(new DagRefineReply(reply, 0m)))
                .RefineAsync(plan, rules, default);
            Assert.Equal(PlanDagOrigin.Rules, result.Origin);
        }
    }

    [Fact]
    public async Task Lowering_the_tier_of_a_sensitive_package_is_rejected()
    {
        var plan = Plan();
        var rules = new RuleBasedDecomposer().Decompose(plan);
        var reply = Json(
            Pkg("007-01", ["src/Hrm.Domain/X/**"], tier: "T1"),
            Pkg("007-02", ["src/Hrm.Infrastructure/Persistence/Migrations/**"], ["007-01"], "T1")
        );
        var result = await Refiner(new FakeModel(new DagRefineReply(reply, 0m)))
            .RefineAsync(plan, rules, default);
        Assert.Equal(PlanDagOrigin.Rules, result.Origin);
    }

    [Fact]
    public async Task Over_budget_stops_and_keeps_the_rule_dag()
    {
        var plan = Plan();
        var rules = new RuleBasedDecomposer().Decompose(plan);
        var model = new FakeModel(new DagRefineReply("not json", 0.04m));
        var result = await Refiner(model, cap: 0.05m, rounds: 5).RefineAsync(plan, rules, default);
        Assert.Equal(PlanDagOrigin.Rules, result.Origin);
        Assert.Equal(2, model.Prompts.Count); // 0.04 -> 0.08 vượt 0.05 ở lần gọi thứ hai
        Assert.True(result.CostUsd > 0.05m);
    }

    [Fact]
    public async Task Model_failure_keeps_the_rule_dag()
    {
        var plan = Plan();
        var rules = new RuleBasedDecomposer().Decompose(plan);
        var result = await Refiner(new ThrowingModel()).RefineAsync(plan, rules, default);
        Assert.Equal(PlanDagOrigin.Rules, result.Origin);
        Assert.Contains(result.Issues, i => i.Code == "LLM_REJECTED");
    }

    private sealed class ThrowingModel : IDagRefinerModel
    {
        public Task<DagRefineReply> CompleteAsync(string prompt, CancellationToken ct) =>
            throw new HttpRequestException("down");
    }

    [Fact]
    public async Task Prompt_masks_secrets_and_marks_the_plan_as_untrusted_data()
    {
        var plan = Plan($"leaked {Token}");
        // PlanSource đã che secret trước khi tới đây; bộ mã hoá dữ liệu che thêm một lớp nữa.
        var rules = new RuleBasedDecomposer().Decompose(plan);
        var model = new FakeModel(new DagRefineReply("not json", 0m));
        await Refiner(model).RefineAsync(plan, rules, default);
        Assert.Single(model.Prompts);
        Assert.DoesNotContain(Token, model.Prompts[0]);
        Assert.Contains("BEGIN PLAN", model.Prompts[0]);
    }

    [Fact]
    public async Task Fenced_json_is_accepted()
    {
        var plan = Plan();
        var rules = new RuleBasedDecomposer().Decompose(plan);
        var reply =
            "```json\n"
            + Json(
                Pkg("007-01", ["src/Hrm.Domain/X/**"], tier: "T1"),
                Pkg("007-02", ["src/Hrm.Infrastructure/Persistence/Migrations/**"], ["007-01"])
            )
            + "\n```";
        var result = await Refiner(new FakeModel(new DagRefineReply(reply, 0m)))
            .RefineAsync(plan, rules, default);
        Assert.Equal(PlanDagOrigin.Llm, result.Origin);
    }
}
