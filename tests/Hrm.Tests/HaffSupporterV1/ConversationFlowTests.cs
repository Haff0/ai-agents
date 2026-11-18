using Hrm.Application.Abstractions.Chat;
using Hrm.Domain.Chat;
using Hrm.Infrastructure.Chat;
using Hrm.Infrastructure.Persistence;
using Hrm.Tests.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.HaffSupporterV1;

public sealed class ConversationFlowTests
{
    [Fact]
    public async Task Personal_PAT_owner_is_a_valid_actor_and_receipts_self_replies_and_edits_do_not_regenerate()
    {
        using var f = new HaffFixture();
        var id = await f.BindingAsync();
        var message = f.Message();
        await f.CycleAsync(id);
        await f.CycleAsync(id);
        f.Rocket.Messages[0] = message with
        {
            Text = "Hey Haff edited",
            Edited = true,
            UpdatedUtc = f.Clock.GetUtcNow().UtcDateTime,
        };
        await f.CycleAsync(id);
        Assert.Equal(1, f.Responder.Calls);
        var turn = Assert.Single(await f.TurnsAsync());
        Assert.Equal("owner", turn.ActorId);
        Assert.Equal(ChatTurnStatus.Completed, turn.Status);
        Assert.Equal(ChatDeliveryStatus.Delivered, Assert.Single(await f.RepliesAsync()).Status);
        var sent = Assert.Single(f.Rocket.Sent);
        Assert.StartsWith("Haff · trợ lý AI", sent.Value.Text);
        // The Rocket _id is the correlation key; it is not echoed into the visible message.
        Assert.DoesNotContain("[haff:", sent.Value.Text);
        Assert.DoesNotContain(sent.Key, sent.Value.Text);
    }

    [Fact]
    public async Task Bare_trigger_asks_without_provider_or_work_request()
    {
        using var f = new HaffFixture();
        var id = await f.BindingAsync();
        f.Message("Hey Haff");
        await f.CycleAsync(id);
        Assert.Equal(0, f.Responder.Calls);
        Assert.Contains("Bạn cần", Assert.Single(f.Rocket.Sent).Value.Text);
        using var s = f.Scope();
        Assert.Empty(
            await s.ServiceProvider.GetRequiredService<AppDbContext>().WorkRequests.ToListAsync()
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Ambiguous_send_is_reconciled_or_held_without_resend_or_AI_retry(
        bool serverReceived
    )
    {
        using var f = new HaffFixture();
        var id = await f.BindingAsync();
        f.Message();
        f.Rocket.TimeoutAfterSend = serverReceived;
        f.Rocket.TimeoutBeforeSend = !serverReceived;
        await f.CycleAsync(id);
        Assert.Equal(ChatDeliveryStatus.Unknown, Assert.Single(await f.RepliesAsync()).Status);
        await f.CycleAsync(id);
        await f.CycleAsync(id);
        Assert.Equal(1, f.Responder.Calls);
        Assert.Equal(1, f.Rocket.SendCalls);
        Assert.Equal(
            serverReceived ? ChatDeliveryStatus.Delivered : ChatDeliveryStatus.Unknown,
            Assert.Single(await f.RepliesAsync()).Status
        );
    }

    [Fact]
    public async Task Definite_429_retries_the_saved_reply_without_generating_again()
    {
        using var f = new HaffFixture();
        var id = await f.BindingAsync();
        f.Message();
        f.Rocket.RejectSend = 429;
        await f.CycleAsync(id);
        Assert.Equal(ChatDeliveryStatus.Pending, Assert.Single(await f.RepliesAsync()).Status);
        f.Rocket.RejectSend = null;
        f.Clock.Advance(TimeSpan.FromSeconds(15));
        await f.CycleAsync(id);
        Assert.Equal(1, f.Responder.Calls);
        Assert.Equal(2, f.Rocket.SendCalls);
        Assert.Equal(ChatDeliveryStatus.Delivered, Assert.Single(await f.RepliesAsync()).Status);
    }

    [Fact]
    public async Task Authorization_failure_pauses_receive_and_send()
    {
        using var f = new HaffFixture();
        var id = await f.BindingAsync();
        f.Message();
        f.Rocket.RejectSend = 401;
        await f.CycleAsync(id);
        using var s = f.Scope();
        var b = await s
            .ServiceProvider.GetRequiredService<AppDbContext>()
            .Set<ChatBinding>()
            .SingleAsync();
        Assert.True(b.ReceivePaused);
        Assert.True(b.SendPaused);
        Assert.Equal("rocket.http_401", b.LastError);
    }

    [Fact]
    public async Task Failed_remote_read_does_not_advance_checkpoint_or_insert_turns()
    {
        using var f = new HaffFixture();
        var id = await f.BindingAsync();
        DateTime before;
        using (var s = f.Scope())
            before = (
                await s
                    .ServiceProvider.GetRequiredService<AppDbContext>()
                    .Set<ChatBinding>()
                    .SingleAsync()
            ).CheckpointUtc;
        f.Message();
        f.Rocket.ReadFailure = new ChatTransportException(
            "rocket.http_429",
            429,
            TimeSpan.FromSeconds(20)
        );
        Assert.False(await f.CycleAsync(id, false));
        Assert.Empty(await f.TurnsAsync());
        using var read = f.Scope();
        var row = await read
            .ServiceProvider.GetRequiredService<AppDbContext>()
            .Set<ChatBinding>()
            .SingleAsync();
        Assert.Equal(before, row.CheckpointUtc);
        Assert.True(row.NextPollUtc >= f.Clock.GetUtcNow().UtcDateTime.AddSeconds(20));
    }

    [Fact]
    public async Task Revocation_during_generation_withholds_output_and_preserves_cost_reservation()
    {
        using var f = new HaffFixture();
        var id = await f.BindingAsync();
        f.Message();
        f.Responder.During = async () =>
        {
            using var s = f.Scope();
            await s
                .ServiceProvider.GetRequiredService<ChatAdminService>()
                .RevokeAsync(id, "owner", default);
        };
        await f.CycleAsync(id);
        var turn = Assert.Single(await f.TurnsAsync());
        Assert.Equal(ChatTurnStatus.Blocked, turn.Status);
        Assert.Equal(0.1m, turn.ReservedUsd);
        Assert.Empty(await f.RepliesAsync());
        Assert.Empty(f.Rocket.Sent);
    }

    [Fact]
    public async Task Interrupted_generation_becomes_Unknown_and_never_invokes_provider_again()
    {
        using var f = new HaffFixture();
        var id = await f.BindingAsync();
        var m = f.Message();
        using (var s = f.Scope())
        {
            var db = s.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Add(
                new ChatTurn
                {
                    TenantId = HaffFixture.TenantA,
                    BindingId = id,
                    ActorId = "owner",
                    SubjectId = "alice",
                    MessageId = m.Id,
                    RootId = m.RootId,
                    CreatedUtc = f.Clock.GetUtcNow().UtcDateTime,
                    MessageUtc = m.CreatedUtc,
                    Status = ChatTurnStatus.Running,
                    ReservedUsd = 0.1m,
                }
            );
            await db.SaveChangesAsync();
        }
        await f.CycleAsync(id);
        Assert.Equal(0, f.Responder.Calls);
        Assert.Equal(ChatTurnStatus.Unknown, Assert.Single(await f.TurnsAsync()).Status);
    }

    [Fact]
    public async Task Provider_failure_is_Unknown_not_automatically_retried()
    {
        using var f = new HaffFixture();
        var id = await f.BindingAsync();
        f.Message();
        f.Responder.Failure = new InvalidOperationException("do-not-expose-provider-secret");
        await f.CycleAsync(id);
        await f.CycleAsync(id);
        Assert.Equal(1, f.Responder.Calls);
        var turn = Assert.Single(await f.TurnsAsync());
        Assert.Equal(ChatTurnStatus.Unknown, turn.Status);
        Assert.DoesNotContain("secret", turn.ErrorCode!);
        Assert.DoesNotContain("do-not-expose", Assert.Single(f.Rocket.Sent).Value.Text);
    }

    [Fact]
    public async Task Multipart_sending_is_ordered_and_does_not_repeat_generation()
    {
        using var f = new HaffFixture();
        var id = await f.BindingAsync();
        f.Message();
        f.Responder.Text = new string('x', 5000);
        await f.CycleAsync(id);
        var replies = await f.RepliesAsync();
        Assert.True(replies.Count > 1);
        Assert.Equal(ChatDeliveryStatus.Delivered, replies[0].Status);
        for (var n = 1; n < replies.Count; n++)
            await f.CycleAsync(id);
        Assert.Equal(1, f.Responder.Calls);
        Assert.All(
            await f.RepliesAsync(),
            r => Assert.Equal(ChatDeliveryStatus.Delivered, r.Status)
        );
        Assert.All(f.Rocket.Sent.Values, m => Assert.True(m.Text.Length <= 2000));
    }

    [Fact]
    public async Task Same_timestamp_receipts_are_unique_while_queue_admission_is_bounded()
    {
        using var f = new HaffFixture();
        var id = await f.BindingAsync();
        var first = f.Message();
        for (var n = 1; n < 250; n++)
            f.Rocket.Messages.Add(first with { Id = "m" + n.ToString("D4"), RootId = "root" + n });
        await f.CycleAsync(id);
        await f.CycleAsync(id);
        var rows = await f.TurnsAsync();
        Assert.Equal(250, rows.Count);
        Assert.Equal(250, rows.Select(x => x.MessageId).Distinct().Count());
        Assert.Equal(150, rows.Count(x => x.ErrorCode == "chat.queue_full"));
        Assert.Equal(2, f.Responder.Calls);
    }

    [Fact]
    public async Task Reset_during_provider_call_forgets_text_and_cancels_the_result()
    {
        using var f = new HaffFixture();
        var id = await f.BindingAsync();
        f.Message();
        f.Responder.During = async () =>
        {
            using var s = f.Scope();
            await s
                .ServiceProvider.GetRequiredService<ChatAdminService>()
                .ResetAsync(id, "root", default);
        };
        await f.CycleAsync(id);
        var turn = Assert.Single(await f.TurnsAsync());
        Assert.Null(turn.ProtectedText);
        Assert.Equal(ChatTurnStatus.Blocked, turn.Status);
        Assert.Equal(ChatBlockCodes.ConversationReset, turn.ErrorCode);
        // The answer is dropped, but the user is told why instead of getting silence.
        Assert.Contains("làm mới", Assert.Single(f.Rocket.Sent).Value.Text);
    }

    [Fact]
    public async Task Retention_erases_content_when_polling_is_disabled_without_erasing_receipts()
    {
        using var f = new HaffFixture();
        var id = await f.BindingAsync();
        f.Message();
        await f.CycleAsync(id);
        f.Clock.Advance(TimeSpan.FromDays(8));
        using var s = f.Scope();
        s.ServiceProvider.GetRequiredService<IOptions<RocketChatOptions>>().Value.Enabled = false;
        await s.ServiceProvider.GetRequiredService<ChatOrchestrator>().MaintainAsync(id, default);
        Assert.Null(Assert.Single(await f.TurnsAsync()).ProtectedText);
        Assert.Null(Assert.Single(await f.RepliesAsync()).ProtectedText);
        f.Clock.Advance(TimeSpan.FromDays(23));
        await s.ServiceProvider.GetRequiredService<ChatOrchestrator>().MaintainAsync(id, default);
        Assert.Empty(await f.TurnsAsync());
    }

    [Fact]
    public async Task Tenant_lease_excludes_a_second_worker_and_releases_after_tracker_clear()
    {
        using var f = new HaffFixture();
        await f.BindingAsync();
        using var a = f.Scope();
        using var b = f.Scope();
        var storeA = a.ServiceProvider.GetRequiredService<ChatStore>();
        var storeB = b.ServiceProvider.GetRequiredService<ChatStore>();
        Assert.True(await storeA.ClaimAsync(HaffFixture.TenantA, "one", default));
        Assert.False(await storeB.ClaimAsync(HaffFixture.TenantA, "two", default));
        a.ServiceProvider.GetRequiredService<AppDbContext>().ChangeTracker.Clear();
        await storeA.ReleaseAsync(default);
        b.ServiceProvider.GetRequiredService<AppDbContext>().ChangeTracker.Clear();
        Assert.True(await storeB.ClaimAsync(HaffFixture.TenantA, "two", default));
    }

    [Fact]
    public async Task Old_lease_cannot_commit_after_another_worker_claims_expired_lease()
    {
        using var f = new HaffFixture();
        var id = await f.BindingAsync();
        using var a = f.Scope();
        using var b = f.Scope();
        var storeA = a.ServiceProvider.GetRequiredService<ChatStore>();
        var storeB = b.ServiceProvider.GetRequiredService<ChatStore>();
        Assert.True(await storeA.ClaimAsync(HaffFixture.TenantA, "one", default));
        var row = await a
            .ServiceProvider.GetRequiredService<AppDbContext>()
            .Set<ChatBinding>()
            .SingleAsync();
        f.Clock.Advance(TimeSpan.FromMinutes(11));
        Assert.True(await storeB.ClaimAsync(HaffFixture.TenantA, "two", default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => storeA.SaveAsync(row, default));
    }

    [Fact]
    public async Task Daily_budget_uses_invocation_day_for_a_yesterday_receipt()
    {
        using var f = new HaffFixture();
        var id = await f.BindingAsync();
        var m = f.Message();
        using (var s = f.Scope())
        {
            var db = s.ServiceProvider.GetRequiredService<AppDbContext>();
            var cipher = s.ServiceProvider.GetRequiredService<ChatContentProtector>();
            var turn = new ChatTurn
            {
                TenantId = HaffFixture.TenantA,
                BindingId = id,
                MessageId = m.Id,
                RootId = m.RootId,
                ActorId = "owner",
                SubjectId = "alice",
                CreatedUtc = f.Clock.GetUtcNow().UtcDateTime.AddDays(-1),
                MessageUtc = m.CreatedUtc,
            };
            turn.ProtectedText = cipher.Protect("hi", turn.TenantId, id, turn.Id);
            db.Add(turn);
            await db.SaveChangesAsync();
            s
                .ServiceProvider.GetRequiredService<IOptions<RocketChatOptions>>()
                .Value.DailyBudgetUsd = 0.1m;
        }
        await f.CycleAsync(id);
        f.Message(id: "m2", root: "other");
        await f.CycleAsync(id);
        Assert.Equal(1, f.Responder.Calls);
        Assert.Equal(
            "chat.quota_exceeded",
            (await f.TurnsAsync()).Single(x => x.MessageId == "m2").ErrorCode
        );
        Assert.True(
            (await f.TurnsAsync()).Single(x => x.MessageId == m.Id).BudgetUtc
                >= f.Clock.GetUtcNow().UtcDateTime.Date
        );
    }

    [Fact]
    public async Task Project_output_is_withheld_if_an_unmapped_audience_member_joins()
    {
        using var f = new HaffFixture();
        var client = new TenancyClient(f);
        var project = await client.CreateProjectAsync(HaffFixture.Alice, "haff shared");
        await client.AddMemberAsync(HaffFixture.Alice, project, HaffFixture.Bob, "Maintainer");
        var id = await f.BindingAsync(project);
        f.Message();
        f.Responder.During = () =>
        {
            f.Rocket.Members.Add("intruder");
            return Task.CompletedTask;
        };
        await f.CycleAsync(id);
        var turn = Assert.Single(await f.TurnsAsync());
        Assert.Equal(ChatTurnStatus.Blocked, turn.Status);
        Assert.Equal(ChatBlockCodes.AudienceNotMapped, turn.ErrorCode);
        // Project output stays withheld; the notice carries no project data and names nobody.
        var notice = Assert.Single(f.Rocket.Sent).Value.Text;
        Assert.Contains("chưa được cấp quyền xem dữ liệu project", notice);
        Assert.DoesNotContain("intruder", notice);
        Assert.DoesNotContain(f.Responder.Text, notice);
    }

    [Fact]
    public async Task Explicit_code_proposal_requires_same_actor_confirmation_and_is_idempotent()
    {
        using var f = new HaffFixture();
        var client = new TenancyClient(f);
        var project = await client.CreateProjectAsync(
            HaffFixture.Alice,
            "haff code",
            repoUrl: "https://github.com/example/repo.git",
            branch: "main"
        );
        await client.AddMemberAsync(HaffFixture.Alice, project, HaffFixture.Bob, "Maintainer");
        var id = await f.BindingAsync(project);
        f.Message("Hey Haff /work change the readme");
        await f.CycleAsync(id);
        var proposal = Assert.Single(await f.TurnsAsync());
        Assert.True(proposal.IsProposal);
        f.Message("Hey Haff /confirm " + proposal.Id.ToString("N"), "m2", "friend");
        await f.CycleAsync(id);
        using (var s = f.Scope())
            Assert.Empty(
                await s
                    .ServiceProvider.GetRequiredService<AppDbContext>()
                    .WorkRequests.ToListAsync()
            );
        f.Message("Hey Haff /confirm " + proposal.Id.ToString("N"), "m3");
        await f.CycleAsync(id);
        f.Message("Hey Haff /confirm " + proposal.Id.ToString("N"), "m4");
        await f.CycleAsync(id);
        using (var s = f.Scope())
        {
            Assert.Single(
                await s
                    .ServiceProvider.GetRequiredService<AppDbContext>()
                    .WorkRequests.ToListAsync()
            );
            var envelopes = await s
                .ServiceProvider.GetRequiredService<AppDbContext>()
                .Set<Hrm.Infrastructure.Messaging.Outbox.OutboxMessage>()
                .Where(x => x.Type == nameof(Hrm.Contracts.Events.WorkRequestCreatedEvent))
                .ToListAsync();
            var created =
                System.Text.Json.JsonSerializer.Deserialize<Hrm.Contracts.Events.WorkRequestCreatedEvent>(
                    Assert.Single(envelopes).Payload,
                    new System.Text.Json.JsonSerializerOptions(
                        System.Text.Json.JsonSerializerDefaults.Web
                    )
                )!;
            Assert.Equal(Hrm.Domain.Tasks.RunTriggerSources.Chat, created.TriggerSource);
        }
        Assert.Equal(0, f.Responder.Calls);
    }

    [Fact]
    public async Task Thread_reply_without_trigger_continues_a_thread_haff_already_answered()
    {
        using var f = new HaffFixture();
        var id = await f.BindingAsync();
        f.Message("Hey Haff, câu đầu", "m1");
        await f.CycleAsync(id);
        f.Message("còn câu này thì sao?", "m2");
        await f.CycleAsync(id);
        await f.CycleAsync(id);
        var turns = await f.TurnsAsync();
        Assert.Equal(2, turns.Count);
        Assert.All(turns, x => Assert.Equal(ChatTurnStatus.Completed, x.Status));
        // Haff's own replies in the thread must not start further turns.
        Assert.Equal(2, f.Responder.Calls);
        Assert.Contains(f.Responder.Inputs.Last().Context, x => x.Id == "m1");
    }

    [Fact]
    public async Task Plain_reply_in_a_thread_haff_never_joined_is_ignored()
    {
        using var f = new HaffFixture();
        var id = await f.BindingAsync();
        f.Message("hello there", "m1");
        await f.CycleAsync(id);
        Assert.Empty(await f.TurnsAsync());
        Assert.Equal(0, f.Responder.Calls);
    }

    [Fact]
    public async Task Follow_up_still_needs_a_grant_and_slash_commands_still_need_the_trigger()
    {
        using var f = new HaffFixture();
        var id = await f.BindingAsync();
        f.Message("Hey Haff, câu đầu", "m1");
        await f.CycleAsync(id);
        f.Message("/work build everything", "m2");
        f.Message("tôi không có quyền", "m3", actor: "stranger");
        await f.CycleAsync(id);
        Assert.Single(await f.TurnsAsync());
        Assert.Equal(1, f.Responder.Calls);
    }

    [Fact]
    public async Task Reset_ends_the_follow_up_window_until_the_next_trigger()
    {
        using var f = new HaffFixture();
        var id = await f.BindingAsync();
        f.Message("Hey Haff, câu đầu", "m1");
        await f.CycleAsync(id);
        using (var s = f.Scope())
            await s
                .ServiceProvider.GetRequiredService<ChatAdminService>()
                .ResetAsync(id, "root", default);
        f.Message("tiếp tục sau khi reset", "m2");
        await f.CycleAsync(id);
        Assert.Single(await f.TurnsAsync());
        f.Message("Hey Haff, quay lại", "m3");
        await f.CycleAsync(id);
        f.Message("và câu này không cần trigger", "m4");
        await f.CycleAsync(id);
        Assert.Equal(3, (await f.TurnsAsync()).Count);
        Assert.Equal(3, f.Responder.Calls);
    }

    [Fact]
    public async Task Ordinary_chat_never_creates_a_job_and_disabled_code_gate_never_proposes()
    {
        using var f = new HaffFixture();
        var id = await f.BindingAsync();
        f.Message("Hey Haff please implement a feature");
        await f.CycleAsync(id);
        using (var s = f.Scope())
            s
                .ServiceProvider.GetRequiredService<IOptions<RocketChatOptions>>()
                .Value.CodeTasksEnabled = false;
        f.Message("Hey Haff /work implement a feature", "m2");
        await f.CycleAsync(id);
        using var scope = f.Scope();
        Assert.Empty(
            await scope
                .ServiceProvider.GetRequiredService<AppDbContext>()
                .WorkRequests.ToListAsync()
        );
        Assert.Equal(1, f.Responder.Calls);
        Assert.DoesNotContain(await f.TurnsAsync(), x => x.IsProposal);
    }

    [Fact]
    public async Task Two_actors_share_only_their_thread_and_past_context_with_no_future_messages()
    {
        using var f = new HaffFixture();
        var id = await f.BindingAsync();
        var one = f.Message("Hey Haff first", "m1");
        f.Message("Hey Haff other room", "outside", room: "room2");
        f.Message("future context only", "future", root: "elsewhere");
        f.Rocket.Messages.Add(
            one with
            {
                Id = "future-same",
                Text = "not yet visible",
                CreatedUtc = one.CreatedUtc.AddSeconds(100),
                UpdatedUtc = one.UpdatedUtc.AddSeconds(100),
            }
        );
        await f.CycleAsync(id);
        var first = f.Responder.Inputs[0];
        Assert.DoesNotContain(first.Context, x => x.Id is "outside" or "future" or "future-same");
        f.Message("Hey Haff second", "m2", "friend");
        await f.CycleAsync(id);
        var second = f.Responder.Inputs.Last();
        Assert.Contains(second.Context, x => x.Id == one.Id);
        Assert.DoesNotContain(second.Context, x => x.RoomId != "room" || x.RootId != "root");
        Assert.Contains(
            (await f.TurnsAsync()),
            x => x.ActorId == "friend" && x.Status == ChatTurnStatus.Completed
        );
    }

    [Fact]
    public async Task Disabled_polling_performs_no_transport_or_provider_work()
    {
        using var f = new HaffFixture();
        var id = await f.BindingAsync();
        f.Message();
        using (var s = f.Scope())
            s.ServiceProvider.GetRequiredService<IOptions<RocketChatOptions>>().Value.Enabled =
                false;
        Assert.False(await f.CycleAsync(id, false));
        Assert.Equal(0, f.Rocket.Reads);
        Assert.Equal(0, f.Responder.Calls);
        Assert.Empty(await f.TurnsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Only_audience_authorized_approved_project_notes_are_provided(
        bool projectBinding
    )
    {
        using var f = new HaffFixture();
        var client = new TenancyClient(f);
        var project = await client.CreateProjectAsync(HaffFixture.Alice, "knowledge");
        await client.AddMemberAsync(HaffFixture.Alice, project, HaffFixture.Bob, "Maintainer");
        using (var s = f.Scope())
        {
            var db = s.ServiceProvider.GetRequiredService<AppDbContext>();
            var approved = Hrm.Domain.Memory.ProjectMemoryNote.Create(
                HaffFixture.TenantA,
                project,
                "Approved shared fact",
                "alice",
                new string('a', 64)
            );
            approved.Approve("alice");
            var pending = Hrm.Domain.Memory.ProjectMemoryNote.Create(
                HaffFixture.TenantA,
                project,
                "Pending private fact",
                "alice",
                new string('b', 64)
            );
            db.AddRange(approved, pending);
            await db.SaveChangesAsync();
        }
        var id = await f.BindingAsync(projectBinding ? project : null);
        f.Message();
        await f.CycleAsync(id);
        var source = Assert.Single(f.Responder.Inputs).SharedProjectKnowledge;
        if (projectBinding)
        {
            Assert.Contains("Approved shared fact", source);
            Assert.Contains("project-memory:", source);
            Assert.DoesNotContain("Pending private fact", source);
        }
        else
            Assert.Null(source);
    }

    [Theory]
    [InlineData("expired")]
    [InlineData("different-thread")]
    [InlineData("changed-repo")]
    [InlineData("revoked-role")]
    public async Task Confirmation_rechecks_expiry_thread_project_snapshot_and_current_execution_role(
        string change
    )
    {
        using var f = new HaffFixture();
        var client = new TenancyClient(f);
        var project = await client.CreateProjectAsync(
            HaffFixture.Alice,
            "confirm",
            repoUrl: "https://github.com/example/repo.git",
            branch: "main"
        );
        await client.AddMemberAsync(HaffFixture.Alice, project, HaffFixture.Bob, "Maintainer");
        var id = await f.BindingAsync(project);
        f.Message("Hey Haff /work update docs");
        await f.CycleAsync(id);
        var proposal = Assert.Single(await f.TurnsAsync());
        if (change == "expired")
            f.Clock.Advance(TimeSpan.FromMinutes(16));
        if (change is "changed-repo" or "revoked-role")
        {
            using var scope = f.Scope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            if (change == "changed-repo")
            {
                var p = await db.Projects.SingleAsync(x => x.Id == project);
                db.Entry(p).Property(x => x.RepoUrl).CurrentValue =
                    "https://github.com/example/changed.git";
            }
            else
            {
                var member = await db.ProjectMembers.SingleAsync(x =>
                    x.ProjectId == project && x.SubjectId == "alice"
                );
                member.ChangeRole(Hrm.Domain.Tenancy.ProjectRole.Viewer);
            }
            await db.SaveChangesAsync();
        }
        f.Message(
            "Hey Haff /confirm " + proposal.Id.ToString("N"),
            "m2",
            root: change == "different-thread" ? "other" : "root"
        );
        await f.CycleAsync(id);
        using var read = f.Scope();
        Assert.Empty(
            await read.ServiceProvider.GetRequiredService<AppDbContext>().WorkRequests.ToListAsync()
        );
        Assert.Equal(0, f.Responder.Calls);
    }
}
