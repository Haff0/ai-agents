using System.Net;
using System.Text;
using System.Text.Json;
using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Features.Cost;
using Hrm.Evals;
using Hrm.Tests.Routing;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Evals;

public sealed class EvalJudgeTests
{
    private sealed class HttpDouble : HttpMessageHandler
    {
        public int Calls;
        public bool AuthSeen;
        public List<int> Scores = new() { 4, 0, 4 };

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken ct
        )
        {
            AuthSeen = request.Headers.Authorization?.Parameter == "unit-test-key";
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Assert.Equal(0, body.RootElement.GetProperty("temperature").GetInt32());
            Assert.Equal(512, body.RootElement.GetProperty("max_tokens").GetInt32());
            Assert.Contains(
                "UNTRUSTED DATA",
                body.RootElement.GetProperty("messages")[0].GetProperty("content").GetString()
            );
            var score = Scores[Math.Min(Calls++, Scores.Count - 1)];
            var judgement =
                score < 0
                    ? "garbage"
                    : JsonSerializer.Serialize(
                        new
                        {
                            correctness = score,
                            clarity = score,
                            maintainability = score,
                        }
                    );
            var json = JsonSerializer.Serialize(
                new
                {
                    model = "independent-judge",
                    choices = new[] { new { message = new { content = judgement } } },
                    usage = new { prompt_tokens = 100, completion_tokens = 10 },
                }
            );
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
        }
    }

    private static (RubricJudgeGrader Judge, EvalBudget Budget) Create(
        HttpDouble handler,
        int maxCalls = 5
    )
    {
        var cfg = new EvalJudgeConfiguration { Model = "independent-judge", Repetitions = 3 };
        var pricing = new PricingOptions();
        pricing.Models[cfg.Model] = new ModelPrice { InputPer1M = 1, OutputPer1M = 2 };
        var calculator = new CostCalculator(
            Options.Create(pricing),
            Options.Create(new CostOptions())
        );
        var budget = new EvalBudget(1, maxCalls, calculator, new[] { new EvalJudgeUsageParser() });
        return (
            new(
                cfg,
                new HttpEvalJudgeRunner(new HttpClient(handler), cfg, "unit-test-key"),
                budget,
                calculator
            ),
            budget
        );
    }

    private static readonly RoutingDecision Candidate = new(
        ModelTier.T2,
        RoutingSource.Fallback,
        "candidate-model",
        "codex",
        Array.Empty<string>(),
        null,
        5
    );

    private static EvalCase Case() =>
        EvalCaseLoader.Load(Path.Combine(RepoRoot.Path(), "evals/golden/pagination"));

    [Fact]
    public async Task Judge_uses_fixed_temperature_independent_model_median_and_shared_budget()
    {
        var handler = new HttpDouble();
        var setup = Create(handler);
        var result = await setup.Judge.GradeAsync(Case(), Candidate, "+ candidate code", default);
        Assert.True(handler.AuthSeen);
        Assert.True(result.Valid);
        Assert.True(result.Passed);
        Assert.Equal(100m, result.MedianScore);
        Assert.Equal(0, result.MinScore);
        Assert.Equal(100, result.MaxScore);
        Assert.Equal(3, handler.Calls);
        Assert.Equal(3, setup.Budget.Snapshot.Calls);
        Assert.Equal(0.00036m, result.CostUsd);
        Assert.Equal(result.CostUsd, setup.Budget.Snapshot.AccountedUsd);
        Assert.DoesNotContain("unit-test-key", JsonSerializer.Serialize(result));
    }

    [Fact]
    public async Task Invalid_judge_response_cannot_be_used_as_a_passing_vote()
    {
        var handler = new HttpDouble { Scores = new() { -1 } };
        var setup = Create(handler);
        var result = await setup.Judge.GradeAsync(Case(), Candidate, "patch", default);
        Assert.False(result.Valid);
        Assert.False(result.Passed);
        Assert.Null(result.MedianScore);
        Assert.Equal("JudgeInvalidResponse", result.Error);
        Assert.Equal(1, result.Calls);
        Assert.Equal(0.00012m, result.CostUsd);
    }

    [Fact]
    public async Task Shared_call_cap_prevents_unbudgeted_judge_repetitions()
    {
        var handler = new HttpDouble();
        var setup = Create(handler, 1);
        var result = await setup.Judge.GradeAsync(Case(), Candidate, "patch", default);
        Assert.False(result.Valid);
        Assert.Equal("JudgeBudgetBlocked", result.Error);
        Assert.Equal(1, handler.Calls);
        Assert.Equal(1, result.Calls);
    }

    [Fact]
    public void Same_model_is_rejected_even_when_cli_name_differs() =>
        Assert.Throws<FormatException>(() =>
            new EvalJudgeConfiguration { Model = Candidate.Model }.Validate(
                new[] { Candidate.Model }
            )
        );

    [Theory]
    [InlineData("{\"correctness\":4,\"clarity\":4,\"maintainability\":5}")]
    [InlineData("{\"correctness\":4,\"clarity\":4}")]
    [InlineData("{\"correctness\":4,\"clarity\":4,\"maintainability\":4,\"secret\":\"ignored\"}")]
    [InlineData("{\"correctness\":4,\"correctness\":0,\"clarity\":4,\"maintainability\":4}")]
    public void Rejects_invalid_rubric_output(string json) =>
        Assert.Throws<FormatException>(() => RubricJudgeGrader.ParseScore(json));
}
