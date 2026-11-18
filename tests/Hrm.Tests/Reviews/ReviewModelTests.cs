using ConnectAI.Abstractions;
using Hrm.Application.Abstractions.Reviews;
using Hrm.Application.Features.Projects;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Tests.Reviews;

[Collection("WorkspaceLifecycle")]
public sealed class ReviewModelTests
{
    [Fact]
    public async Task Unknown_feedback_uses_bounded_tool_free_HTTP_and_round_ledger_then_answers_once()
    {
        var fake = new Connection();
        using var rig = new ReviewTestRig(
            false,
            Config(),
            services =>
            {
                services.AddSingleton<IAiConnectionFactory>(fake);
                services.AddSingleton<IProjectPolicyProvider>(
                    new ReviewTestRig.Policies(false, true)
                );
            }
        );
        rig.Host.Items.Clear();
        rig.Host.Items.Add(new("comment:9", 9, "comment", "alice", "hmm"));
        await rig.ProcessAsync();
        await rig.ProcessAsync();
        Assert.Single(fake.Requests);
        Assert.Equal(512, fake.Requests.Single().MaxOutputTokens);
        Assert.Contains("untrusted_data", fake.Requests.Single().Prompt);
        Assert.Empty(rig.Pipeline.Cli.Calls);
        Assert.Single(rig.Host.Replies);
        Assert.Contains("short answer", rig.Host.Replies.Single().Value);
        using var scope = rig.Scope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var run = await db.AgentRuns.SingleAsync();
        var round = await db.ReviewRounds.SingleAsync();
        Assert.Equal(round.Id, run.ReviewRoundId);
        Assert.Equal("ReviewFix", run.RunKind);
        Assert.Equal("review-classifier/classify", run.PromptTemplateId);
        Assert.Equal(1, run.PromptTemplateVersion);
        Assert.Equal(round.Id, Assert.Single(rig.Pipeline.BudgetGuard.Contexts).ReviewRoundId);
    }

    [Fact]
    public async Task Project_network_denial_blocks_classifier_HTTP_before_provider_invocation()
    {
        var fake = new Connection();
        using var rig = new ReviewTestRig(
            false,
            Config(),
            s => s.AddSingleton<IAiConnectionFactory>(fake)
        );
        rig.Host.Items.Clear();
        rig.Host.Items.Add(new("comment:9", 9, "comment", "alice", "hmm"));
        await rig.ProcessAsync();
        Assert.Empty(fake.Requests);
        Assert.Empty(rig.Pipeline.Cli.Calls);
        Assert.Empty(rig.Host.Pushes);
    }

    private static Dictionary<string, string?> Config() =>
        new()
        {
            ["ReviewFollowUp:ModelClassification"] = "true",
            ["ReviewFollowUp:ClassifierConnection"] = "review-test",
            ["AiConnections:review-test:Kind"] = "Http",
            ["AiConnections:review-test:Provider"] = "anthropic",
            ["AiConnections:review-test:Model"] = "claude-haiku-5-5",
        };

    private sealed class Connection : IAiConnectionFactory, ITextGenerationClient
    {
        public List<AiTextRequest> Requests { get; } = [];

        public ITextGenerationClient Get(string name)
        {
            Assert.Equal("review-test", name);
            return this;
        }

        public Task<AiTextResult> GenerateAsync(
            AiTextRequest request,
            CancellationToken ct = default
        )
        {
            Requests.Add(request);
            return Task.FromResult(
                new AiTextResult(
                    "{\"kind\":\"question\",\"answer\":\"A short answer; please ask the maintainer for details.\"}",
                    new(10, 10),
                    "claude-haiku-5-5"
                )
            );
        }
    }
}
