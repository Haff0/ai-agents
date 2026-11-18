using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Chat;
using Hrm.Domain.Chat;
using Hrm.Infrastructure.Chat;
using Hrm.Infrastructure.Persistence;
using Hrm.Tests.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.HaffSupporterV1;

/// <summary>The wording of what Haff says to users (plan 065): clear next step, no internal ids or machine paths.</summary>
public sealed class ChatMessageTextTests
{
    private const string Repo = "https://github.com/example/repo.git";

    private static string LastReply(HaffFixture f) => f.Rocket.Sent.Values.Last().Text;

    private static void AssertNoInternalIds(string text)
    {
        Assert.DoesNotMatch(new Regex("[0-9a-fA-F]{32}"), text);
        Assert.DoesNotMatch(
            new Regex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}"),
            text
        );
        Assert.DoesNotContain("chat.", text);
        Assert.DoesNotContain("/api/", text);
    }

    private static async Task<(HaffFixture Fixture, Guid Binding, Guid Project)> CodeRoomAsync(
        string role = "Maintainer"
    )
    {
        var f = new HaffFixture();
        var client = new TenancyClient(f);
        var project = await client.CreateProjectAsync(
            HaffFixture.Alice,
            "haff code",
            repoUrl: Repo,
            branch: "main"
        );
        await client.AddMemberAsync(HaffFixture.Alice, project, HaffFixture.Bob, role);
        return (f, await f.BindingAsync(project), project);
    }

    private static async Task<ChatTurn> ProposeAsync(HaffFixture f, Guid binding)
    {
        f.Message("Hey Haff /work change the readme");
        await f.CycleAsync(binding);
        return Assert.Single(await f.TurnsAsync());
    }

    [Fact]
    public async Task Proposal_names_the_project_and_repo_and_gives_a_short_code_without_internal_ids()
    {
        var (f, id, _) = await CodeRoomAsync();
        using var _f = f;
        var proposal = await ProposeAsync(f, id);
        var text = LastReply(f);
        Assert.Contains("“haff code”", text);
        Assert.Contains("example/repo", text);
        Assert.Contains("change the readme", text);
        Assert.DoesNotContain("https://", text);
        Assert.Contains("Hey Haff /confirm " + proposal.Id.ToString("N")[..8], text);
        AssertNoInternalIds(text.Replace(proposal.Id.ToString("N")[..8], ""));
    }

    [Fact]
    public async Task Short_code_creates_exactly_one_work_request_and_the_reply_links_to_the_dashboard()
    {
        var (f, id, _) = await CodeRoomAsync();
        using var _f = f;
        var proposal = await ProposeAsync(f, id);
        var code = proposal.Id.ToString("N")[..8];
        f.Message("Hey Haff /confirm " + code, "m2");
        await f.CycleAsync(id);
        f.Message("Hey Haff /confirm " + code.ToUpperInvariant(), "m3");
        await f.CycleAsync(id);
        using var s = f.Scope();
        var work = Assert.Single(
            await s.ServiceProvider.GetRequiredService<AppDbContext>().WorkRequests.ToListAsync()
        );
        var text = LastReply(f);
        Assert.Contains("Đã tạo tác vụ code “change the readme”", text);
        Assert.Contains($"https://hrm.example.com/requests/{work.Id}", text);
        Assert.DoesNotContain("/api/", text);
    }

    [Theory]
    [InlineData("expired", "đã quá 15 phút")]
    [InlineData("different-thread", "không thấy đề xuất nào")]
    [InlineData("other-actor", "không thấy đề xuất nào")]
    [InlineData("changed-repo", "đã thay đổi")]
    [InlineData("bad-code", "Mã xác nhận chưa đúng")]
    [InlineData("unknown-code", "không thấy đề xuất nào")]
    public async Task Confirm_failure_tells_the_user_what_to_do_next(string change, string expected)
    {
        var (f, id, project) = await CodeRoomAsync();
        using var _f = f;
        var proposal = await ProposeAsync(f, id);
        var code = proposal.Id.ToString("N")[..8];
        if (change == "expired")
            f.Clock.Advance(TimeSpan.FromMinutes(16));
        if (change == "changed-repo")
        {
            using var scope = f.Scope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var p = await db.Projects.SingleAsync(x => x.Id == project);
            db.Entry(p).Property(x => x.RepoUrl).CurrentValue =
                "https://github.com/example/changed.git";
            await db.SaveChangesAsync();
        }
        f.Message(
            "Hey Haff /confirm "
                + (
                    change == "bad-code" ? "nope"
                    : change == "unknown-code" ? "00000000"
                    : code
                ),
            "m2",
            actor: change == "other-actor" ? "friend" : "owner",
            root: change == "different-thread" ? "other" : "root"
        );
        await f.CycleAsync(id);
        var text = LastReply(f);
        Assert.Contains(expected, text);
        AssertNoInternalIds(text);
        using var s = f.Scope();
        Assert.Empty(
            await s.ServiceProvider.GetRequiredService<AppDbContext>().WorkRequests.ToListAsync()
        );
    }

    [Fact]
    public async Task Bare_work_command_explains_how_to_use_it_instead_of_asking_the_ai()
    {
        var (f, id, _) = await CodeRoomAsync();
        using var _f = f;
        f.Message("Hey Haff /work");
        await f.CycleAsync(id);
        Assert.Contains("mô tả việc cần làm", LastReply(f));
        Assert.Equal(0, f.Responder.Calls);
    }

    [Fact]
    public async Task Viewer_is_told_about_missing_permission_not_a_disabled_feature()
    {
        var (f, id, _) = await CodeRoomAsync("Viewer");
        using var _f = f;
        f.Message("Hey Haff /work change the readme", actor: "friend");
        await f.CycleAsync(id);
        var text = LastReply(f);
        Assert.Contains("chưa có quyền tạo tác vụ code", text);
        Assert.DoesNotContain("chưa được bật", text);
    }

    [Fact]
    public async Task Disabled_code_tasks_say_the_feature_is_off()
    {
        var (f, id, _) = await CodeRoomAsync();
        using var _f = f;
        using (var s = f.Scope())
            s
                .ServiceProvider.GetRequiredService<IOptions<RocketChatOptions>>()
                .Value.CodeTasksEnabled = false;
        f.Message("Hey Haff /work change the readme");
        await f.CycleAsync(id);
        Assert.Contains("chưa được bật", LastReply(f));
    }

    [Fact]
    public async Task A_room_without_project_says_so_instead_of_blaming_permissions()
    {
        using var f = new HaffFixture();
        var id = await f.BindingAsync();
        f.Message("Hey Haff /work change the readme");
        await f.CycleAsync(id);
        var text = LastReply(f);
        Assert.Contains("chưa gắn với project nào", text);
        Assert.DoesNotContain("chưa có quyền", text);
    }

    [Theory]
    [InlineData(true, "khoảng 10 phút")]
    [InlineData(false, "hết ngân sách")]
    public async Task Quota_message_says_which_limit_was_reached_and_when_to_retry(
        bool rate,
        string expected
    )
    {
        using var f = new HaffFixture();
        var id = await f.BindingAsync();
        using (var s = f.Scope())
        {
            var options = s.ServiceProvider.GetRequiredService<IOptions<RocketChatOptions>>().Value;
            if (rate)
                options.RequestsPerWindow = 1;
            else
                options.DailyBudgetUsd = options.MaxTurnUsd;
        }
        f.Message(id: "one");
        await f.CycleAsync(id);
        f.Message(id: "two");
        await f.CycleAsync(id);
        Assert.Equal(1, f.Responder.Calls);
        Assert.Contains(expected, LastReply(f));
    }

    [Fact]
    public async Task Provider_failure_message_tells_the_user_to_open_a_new_thread()
    {
        using var f = new HaffFixture();
        var id = await f.BindingAsync();
        f.Message();
        f.Responder.Failure = new InvalidOperationException("do-not-expose-provider-secret");
        await f.CycleAsync(id);
        var text = LastReply(f);
        Assert.Contains("thread mới", text);
        AssertNoInternalIds(text);
        Assert.DoesNotContain("do-not-expose", text);
    }

    private static async Task<(HaffFixture Fixture, Guid Binding, Guid Work)> ConfirmedWorkAsync()
    {
        var (f, id, _) = await CodeRoomAsync();
        var proposal = await ProposeAsync(f, id);
        f.Message("Hey Haff /confirm " + proposal.Id.ToString("N")[..8], "m2");
        await f.CycleAsync(id);
        using var s = f.Scope();
        var work = await s
            .ServiceProvider.GetRequiredService<AppDbContext>()
            .WorkRequests.SingleAsync();
        return (f, id, work.Id);
    }

    private static async Task ChangeWorkAsync(
        HaffFixture f,
        Guid work,
        Action<Hrm.Domain.Tasks.WorkRequest> change
    )
    {
        using var s = f.Scope();
        var db = s.ServiceProvider.GetRequiredService<AppDbContext>();
        change(await db.WorkRequests.SingleAsync(x => x.Id == work));
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task In_between_work_states_stay_silent_and_a_pull_request_is_reported_once_on_completion()
    {
        var (f, id, work) = await ConfirmedWorkAsync();
        using var _f = f;
        var sentAfterConfirm = f.Rocket.Sent.Count;
        await ChangeWorkAsync(f, work, w => w.MarkRunning());
        await f.CycleAsync(id);
        Assert.Equal(sentAfterConfirm, f.Rocket.Sent.Count);
        await ChangeWorkAsync(
            f,
            work,
            w =>
            {
                w.SetPullRequest("https://github.com/example/repo/pull/7", 7, null);
                w.MarkCompleted("done");
            }
        );
        await f.CycleAsync(id);
        var text = LastReply(f);
        Assert.Equal(sentAfterConfirm + 1, f.Rocket.Sent.Count);
        Assert.Contains("“change the readme” đã hoàn tất", text);
        Assert.Contains("https://github.com/example/repo/pull/7", text);
        Assert.DoesNotContain("Haff:", text);
        Assert.DoesNotContain("WorkRequest", text);
        await f.CycleAsync(id);
        Assert.Equal(sentAfterConfirm + 1, f.Rocket.Sent.Count);
    }

    [Fact]
    public async Task Failed_work_links_to_the_page_and_never_repeats_the_raw_failure_text()
    {
        var (f, id, work) = await ConfirmedWorkAsync();
        using var _f = f;
        await ChangeWorkAsync(
            f,
            work,
            w =>
            {
                w.MarkRunning();
                w.MarkFailed("Unhandled exception at C:\\src\\Secret\\Runner.cs:42 stack trace");
            }
        );
        await f.CycleAsync(id);
        var text = LastReply(f);
        Assert.Contains("không hoàn thành được", text);
        Assert.Contains($"https://hrm.example.com/requests/{work}", text);
        Assert.DoesNotContain("C:\\", text);
        Assert.DoesNotContain("stack trace", text);
        Assert.DoesNotContain("Failed", text);
    }

    [Fact]
    public async Task Waiting_for_approval_and_cancellation_are_each_reported()
    {
        var (f, id, work) = await ConfirmedWorkAsync();
        using var _f = f;
        await ChangeWorkAsync(
            f,
            work,
            w =>
            {
                w.MarkRunning();
                w.AwaitApproval();
            }
        );
        await f.CycleAsync(id);
        Assert.Contains("đang chờ duyệt", LastReply(f));
        await ChangeWorkAsync(f, work, w => w.RejectApproval());
        await f.CycleAsync(id);
        Assert.Contains("đã bị hủy", LastReply(f));
    }

    [Fact]
    public async Task Too_long_message_gets_one_notice_per_thread_per_window_and_never_reaches_the_ai()
    {
        using var f = new HaffFixture();
        var id = await f.BindingAsync();
        using (var s = f.Scope())
            s
                .ServiceProvider.GetRequiredService<IOptions<RocketChatOptions>>()
                .Value.MaxInputChars = 10;
        f.Message("Hey Haff " + new string('x', 50), "m1");
        await f.CycleAsync(id);
        Assert.Contains("dài quá 10 ký tự", LastReply(f));
        f.Message("Hey Haff " + new string('y', 50), "m2");
        await f.CycleAsync(id);
        Assert.Single(f.Rocket.Sent);
        f.Clock.Advance(TimeSpan.FromMinutes(11));
        f.Message("Hey Haff " + new string('z', 50), "m3");
        await f.CycleAsync(id);
        Assert.Equal(2, f.Rocket.Sent.Count);
        Assert.Equal(0, f.Responder.Calls);
        var turns = await f.TurnsAsync();
        Assert.Equal(ChatBlockCodes.InputTooLong, turns.Single(x => x.MessageId == "m1").ErrorCode);
        Assert.EndsWith(".muted", turns.Single(x => x.MessageId == "m2").ErrorCode);
    }

    [Fact]
    public async Task A_full_queue_tells_the_user_to_retry_later()
    {
        using var f = new HaffFixture();
        var id = await f.BindingAsync();
        using (var s = f.Scope())
            s.ServiceProvider.GetRequiredService<IOptions<RocketChatOptions>>().Value.MaxQueue = 0;
        f.Message();
        await f.CycleAsync(id);
        Assert.Contains("nhiều yêu cầu cùng lúc", LastReply(f));
        Assert.Equal(0, f.Responder.Calls);
    }

    [Fact]
    public async Task People_without_a_grant_get_no_notice_even_for_a_too_long_message()
    {
        using var f = new HaffFixture();
        var id = await f.BindingAsync();
        using (var s = f.Scope())
            s
                .ServiceProvider.GetRequiredService<IOptions<RocketChatOptions>>()
                .Value.MaxInputChars = 10;
        f.Message("Hey Haff " + new string('x', 50), "m1", actor: "stranger");
        await f.CycleAsync(id);
        Assert.Empty(await f.TurnsAsync());
        Assert.Empty(f.Rocket.Sent);
    }

    [Fact]
    public async Task A_revoked_user_gets_no_notice_when_access_disappears_during_the_answer()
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
        Assert.Equal(ChatTurnStatus.Blocked, Assert.Single(await f.TurnsAsync()).Status);
        Assert.Empty(f.Rocket.Sent);
    }
}
