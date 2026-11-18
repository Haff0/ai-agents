using System.Text.Json;
using Hrm.Application.Abstractions;
using Hrm.Application.Abstractions.MultiRepo;
using Hrm.Application.Features.Approvals;
using Hrm.Application.Features.WorkRequests.GetWorkRequest;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.MultiRepo;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Tests.MultiRepo;

[Collection("WorkspaceLifecycle")]
public sealed class RepositoryWorkflowTests
{
    [Fact]
    public async Task Two_real_checkouts_execute_DAG_and_publish_cross_referenced_PRs_with_repo_lineage()
    {
        using var rig = new MultiRepoTestRig();
        await rig.ExecuteAsync();
        Assert.Equal(
            new[] { "AI:contracts", "AI:service" },
            rig.Events.Where(e => e.StartsWith("AI:"))
        );
        Assert.True(rig.Events.IndexOf("access:service") < rig.Events.IndexOf("AI:contracts"));
        Assert.Equal(2, rig.Access.Publications.Count);
        Assert.All(
            rig.Access.Bodies.Values,
            body =>
            {
                Assert.Contains("acme/contracts#42", body);
                Assert.Contains("acme/service#42", body);
            }
        );
        var serviceCall = rig.Pipeline.Cli.Calls.Single(c => c.Prompt.Contains("Icontracts"));
        Assert.Contains("Readonly dependency contracts", serviceCall.Prompt);
        Assert.DoesNotContain("Iservice", serviceCall.Prompt);
        Assert.All(
            await rig.RowsAsync(),
            r =>
            {
                Assert.Equal("Published", r.State);
                Assert.NotNull(r.CommitSha);
            }
        );
        Assert.Empty(rig.Workspaces.Live);
        using var scope = rig.Scope();
        var result = await scope
            .ServiceProvider.GetRequiredService<GetWorkRequestHandler>()
            .HandleResultAsync(rig.Id, default);
        Assert.Equal("AllOpen", result!.LinkedPullRequestState);
        Assert.Equal(2, result.Repositories!.Count);
        Assert.All(
            result.Runs,
            r => Assert.Contains(r.RepoAlias, new[] { "contracts", "service" })
        );
    }

    [Fact]
    public async Task Whole_set_waits_for_plan_and_diff_approval_and_resume_never_repeats_AI()
    {
        using var rig = new MultiRepoTestRig(
            approval: true,
            integration: ["dotnet test integration.csproj"]
        );
        await Assert.ThrowsAsync<ApprovalPausedException>(() => rig.ExecuteAsync());
        Assert.Empty(rig.Pipeline.Cli.Calls);
        await rig.ApproveAsync();
        await Assert.ThrowsAsync<ApprovalPausedException>(() => rig.ExecuteAsync());
        Assert.Empty(rig.Access.Publications);
        using (var scope = rig.Scope())
        {
            var pending = await scope
                .ServiceProvider.GetRequiredService<IApprovalService>()
                .GetLatestAsync(rig.Id, default);
            var batch = JsonSerializer.Deserialize<DiffApprovalPayload>(pending!.Snapshot)!;
            Assert.Equal(2, batch.RepoDiffs!.Count);
            Assert.Contains("integration.csproj", batch.Summary);
            Assert.Contains("Icontracts", batch.RepoDiffs[0].Patch);
            Assert.Contains("Iservice", batch.RepoDiffs[1].Patch);
        }
        var calls = rig.Pipeline.Cli.Calls.Count;
        var validations = rig.Integration.Calls.Count;
        await rig.ApproveAsync();
        await rig.ExecuteAsync();
        Assert.Equal(calls, rig.Pipeline.Cli.Calls.Count);
        Assert.Equal(validations, rig.Integration.Calls.Count);
        Assert.Equal(2, rig.Access.Publications.Count);
        Assert.Empty(rig.Workspaces.Live);
    }

    [Fact]
    public async Task Mutating_second_artifact_after_approval_blocks_entire_set()
    {
        using var rig = new MultiRepoTestRig(approval: true);
        await Assert.ThrowsAsync<ApprovalPausedException>(() => rig.ExecuteAsync());
        await rig.ApproveAsync();
        await Assert.ThrowsAsync<ApprovalPausedException>(() => rig.ExecuteAsync());
        await rig.ApproveAsync();
        using (var scope = rig.Scope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var row = await db.WorkRequestRepos.SingleAsync(r => r.Alias == "service");
            db.Entry(row).Property(r => r.Snapshot).CurrentValue = row.Snapshot!.Replace(
                "Iservice",
                "Iunapproved"
            );
            await db.SaveChangesAsync();
        }
        var calls = rig.Pipeline.Cli.Calls.Count;
        await Assert.ThrowsAsync<MultiRepoException>(() => rig.ExecuteAsync());
        Assert.Empty(rig.Access.Publications);
        Assert.Equal(calls, rig.Pipeline.Cli.Calls.Count);
    }

    [Fact]
    public async Task Publication_retry_keeps_accepted_artifacts_and_previous_PR_identity()
    {
        using var rig = new MultiRepoTestRig();
        rig.Access.FailPublishOnce = MultiRepoTestRig.Url("service");
        await Assert.ThrowsAsync<IOException>(() => rig.ExecuteAsync());
        var rows = await rig.RowsAsync();
        Assert.Equal("Published", rows[0].State);
        Assert.Equal("Accepted", rows[1].State);
        Assert.NotNull(rows[1].CommitSha);
        var calls = rig.Pipeline.Cli.Calls.Count;
        await rig.ExecuteAsync();
        Assert.Equal(calls, rig.Pipeline.Cli.Calls.Count);
        Assert.Equal(2, rig.Access.Publications.Count);
        Assert.Equal(rows[1].CommitSha, (await rig.RowsAsync())[1].CommitSha);
        Assert.Empty(rig.Workspaces.Live);
    }

    [Fact]
    public async Task Readonly_dependency_produces_context_without_implementation_or_PR()
    {
        using var rig = new MultiRepoTestRig(readOnly: true);
        await rig.ExecuteAsync();
        Assert.Single(rig.Pipeline.Cli.Calls);
        Assert.Contains("IOriginal", rig.Pipeline.Cli.Calls.Single().Prompt);
        Assert.Single(rig.Access.Publications);
        Assert.Equal(
            MultiRepoTestRig.Url("service"),
            rig.Access.Publications.Single().RepositoryUrl
        );
        Assert.Equal("ReadOnly", (await rig.RowsAsync())[0].State);
        Assert.Empty(rig.Workspaces.Live);
    }

    [Fact]
    public async Task Analyze_mode_never_invokes_AI_or_publishes_any_target()
    {
        using var rig = new MultiRepoTestRig(mode: "analyze");
        await rig.ExecuteAsync();
        Assert.Empty(rig.Pipeline.Cli.Calls);
        Assert.Empty(rig.Access.Publications);
        Assert.All(await rig.RowsAsync(), r => Assert.Equal("ReadOnly", r.State));
        Assert.Empty(rig.Workspaces.Live);
    }

    [Fact]
    public async Task Access_denied_on_second_repo_fails_before_any_paid_call()
    {
        using var rig = new MultiRepoTestRig();
        rig.Access.Deny = MultiRepoTestRig.Url("service");
        await Assert.ThrowsAsync<IOException>(() => rig.ExecuteAsync());
        Assert.Empty(rig.Pipeline.Cli.Calls);
        Assert.Empty(rig.Access.Publications);
        Assert.Empty(rig.Workspaces.Live);
    }

    [Fact]
    public async Task Rejected_dependency_blocks_consumer_without_publication()
    {
        using var rig = new MultiRepoTestRig();
        rig.Pipeline.Review.Reject = true;
        await Assert.ThrowsAsync<MultiRepoException>(() => rig.ExecuteAsync());
        Assert.DoesNotContain("AI:service", rig.Events);
        Assert.All(await rig.RowsAsync(), r => Assert.Equal("Blocked", r.State));
        Assert.Contains("dependency", (await rig.RowsAsync())[1].Outcome!);
        Assert.Empty(rig.Access.Publications);
        Assert.Empty(rig.Workspaces.Live);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failed_or_mutating_cross_repo_verification_blocks_all_PRs(bool mutation)
    {
        using var rig = new MultiRepoTestRig(integration: ["dotnet test integration.csproj"]);
        rig.Integration.Mutate = mutation;
        rig.Integration.Fail = !mutation;
        await Assert.ThrowsAsync<MultiRepoException>(() => rig.ExecuteAsync());
        Assert.Empty(rig.Access.Publications);
        Assert.Empty(rig.Workspaces.Live);
    }

    [Fact]
    public async Task Cross_repo_verification_gets_readonly_dependency_mount_and_project_network_policy()
    {
        using var rig = new MultiRepoTestRig(integration: ["dotnet test integration.csproj"]);
        await rig.ExecuteAsync();
        var call = Assert.Single(rig.Integration.Calls);
        Assert.False(call.Policy!.AllowNetwork);
        var mount = Assert.Single(call.Policy.ReadOnlyMounts);
        Assert.True(mount.ReadOnly);
        Assert.Equal("/repos/contracts", mount.ContainerPath);
        Assert.NotEqual(call.Path, mount.HostPath);
        Assert.Empty(rig.Workspaces.Live);
    }

    [Fact]
    public async Task Pinned_repository_declaration_runs_custom_validation_before_and_after_each_package()
    {
        using var rig = new MultiRepoTestRig(declaration: "{\"commands\":[\"npm test\"]}");
        await rig.ExecuteAsync();
        Assert.Equal(4, rig.Integration.Calls.Count);
        Assert.All(
            rig.Integration.Calls,
            c =>
            {
                Assert.Equal(new[] { "npm test" }, c.Commands);
                Assert.Empty(c.Policy!.ReadOnlyMounts);
            }
        );
        Assert.All(
            await rig.RowsAsync(),
            r => Assert.Contains("npm test", r.ValidationCommandsJson!)
        );
        Assert.Empty(rig.Workspaces.Live);
    }

    [Theory]
    [InlineData("{\"commands\":[\"sh -c evil\"]}")]
    [InlineData("{\"commands\":[\"npm test\"],\"extra\":true}")]
    public async Task Unsafe_or_unknown_validation_declaration_is_rejected_before_AI(
        string declaration
    )
    {
        using var rig = new MultiRepoTestRig(declaration: declaration);
        await Assert.ThrowsAnyAsync<Exception>(() => rig.ExecuteAsync());
        Assert.Empty(rig.Pipeline.Cli.Calls);
        Assert.Empty(rig.Access.Publications);
        Assert.Empty(rig.Workspaces.Live);
    }

    [Fact]
    public async Task Cancellation_inside_package_blocks_interrupted_repo_and_cleans_all_live_worktrees()
    {
        using var rig = new MultiRepoTestRig();
        using var cancel = new CancellationTokenSource();
        rig.Pipeline.Cli.Behavior = (_, ct) =>
        {
            cancel.Cancel();
            ct.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            rig.ExecuteAsync(cancel.Token)
        );
        Assert.Empty(rig.Access.Publications);
        Assert.Empty(rig.Workspaces.Live);
        Assert.Equal("Blocked", (await rig.RowsAsync())[0].State);
    }

    [Fact]
    public async Task Observed_merge_states_update_result_without_merging_or_replaying_implementation()
    {
        using var rig = new MultiRepoTestRig();
        await rig.ExecuteAsync();
        using (var scope = rig.Scope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.WorkRequests.SingleAsync()).MarkCompleted("done");
            await db.SaveChangesAsync();
        }
        var calls = rig.Pipeline.Cli.Calls.Count;
        rig.Access.States[MultiRepoTestRig.Url("contracts")] = "merged";
        using (var scope = rig.Scope())
        {
            await scope
                .ServiceProvider.GetRequiredService<LinkedPullRequestSynchronizer>()
                .RefreshAsync(rig.Id, default);
            var result = await scope
                .ServiceProvider.GetRequiredService<GetWorkRequestHandler>()
                .HandleResultAsync(rig.Id, default);
            Assert.Equal("PartiallyMerged", result!.LinkedPullRequestState);
        }
        rig.Access.States[MultiRepoTestRig.Url("service")] = "merged";
        using (var scope = rig.Scope())
        {
            await scope
                .ServiceProvider.GetRequiredService<LinkedPullRequestSynchronizer>()
                .RefreshAsync(rig.Id, default);
            var result = await scope
                .ServiceProvider.GetRequiredService<GetWorkRequestHandler>()
                .HandleResultAsync(rig.Id, default);
            Assert.Equal("Merged", result!.LinkedPullRequestState);
        }
        Assert.Equal(calls, rig.Pipeline.Cli.Calls.Count);
        Assert.Equal(2, rig.Access.Publications.Count);
    }

    [Theory]
    [InlineData("open", "AllOpen")]
    [InlineData("changes_requested", "AllOpen")]
    [InlineData("closed", "PartiallyClosed")]
    public async Task Status_polling_keeps_review_requests_open_and_does_not_extend_content_retention_for_unchanged_primary(
        string state,
        string expected
    )
    {
        using var rig = new MultiRepoTestRig();
        await rig.ExecuteAsync();
        DateTime updated;
        using (var scope = rig.Scope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var parent = await db.WorkRequests.SingleAsync();
            parent.MarkCompleted("done");
            updated = parent.UpdatedUtc;
            await db.SaveChangesAsync();
        }
        rig.Access.States[MultiRepoTestRig.Url("contracts")] = state;
        using var observation = rig.Scope();
        await observation
            .ServiceProvider.GetRequiredService<LinkedPullRequestSynchronizer>()
            .RefreshAsync(rig.Id, default);
        var result = await observation
            .ServiceProvider.GetRequiredService<GetWorkRequestHandler>()
            .HandleResultAsync(rig.Id, default);
        Assert.Equal(expected, result!.LinkedPullRequestState);
        Assert.Equal(
            updated,
            (
                await observation
                    .ServiceProvider.GetRequiredService<AppDbContext>()
                    .WorkRequests.SingleAsync()
            ).UpdatedUtc
        );
    }

    [Fact]
    public async Task Oversized_pinned_validation_declaration_cannot_silently_fall_back_to_default_commands()
    {
        using var rig = new MultiRepoTestRig(
            declaration: "{\"commands\":[\"npm test\"]}" + new string(' ', 65000)
        );
        await Assert.ThrowsAsync<MultiRepoException>(() => rig.ExecuteAsync());
        Assert.Empty(rig.Pipeline.Cli.Calls);
        Assert.Empty(rig.Workspaces.Live);
    }
}
