using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Hrm.Application.Abstractions;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Messaging;
using Hrm.Application.Features.WorkRequests.Lifecycle;
using Hrm.Application.Observability;
using Hrm.Contracts.Events;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Messaging;
using Hrm.Infrastructure.Messaging.Inbox;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Repositories;
using Hrm.Worker;
using Hrm.Worker.Consumers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hrm.Tests.Messaging;

public class WorkMessageProcessorTests
{
    [Theory]
    [InlineData("api", "api", false)]
    [InlineData("chat", "chat", false)]
    [InlineData("schedule", "schedule", false)]
    [InlineData("issue_intake", "issue_intake", false)]
    [InlineData(null, "unknown", false)]
    [InlineData("repair", "unknown", false)]
    [InlineData("api", "api", true)]
    public async Task MessageOriginReachesAwaitedPipelineAndRestoresContext(
        string? origin,
        string expected,
        bool fail
    )
    {
        await using var h = new Harness();
        var id = await h.SeedAsync();
        using var outer = RunTriggerSourceContext.Enter(
            Guid.NewGuid(),
            Guid.NewGuid(),
            RunTriggerSources.Chat
        );
        var previous = RunTriggerSourceContext.Current;
        h.Pipeline.Behavior = async (request, _) =>
        {
            await Task.Yield();
            Assert.Equal(expected, RunTriggerSourceContext.Resolve(request.Id, request.TenantId));
            Assert.Equal(request.TenantId, RunTriggerSourceContext.Current!.TenantId);
            if (fail)
                throw new InvalidOperationException("expected failure");
            return "done";
        };
        var evt = new WorkRequestCreatedEvent(Guid.NewGuid(), DateTime.UtcNow, "trigger", id, "t")
        {
            TriggerSource = origin,
        };
        var payload = JsonSerializer.Serialize(
            evt,
            new JsonSerializerOptions
            {
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            }
        );
        var result = await h.Processor.ProcessAsync(
            new IncomingMessage(payload, evt.EventId.ToString(), null),
            default
        );
        Assert.Equal(DeliveryAction.Ack, result.Action);
        Assert.Equal(1, h.Pipeline.Count);
        Assert.Same(previous, RunTriggerSourceContext.Current);
    }

    [Fact]
    public async Task PersistedTraceContextIsRestoredBeforePipelineAndCliSpans()
    {
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == HrmTelemetry.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) =>
                ActivitySamplingResult.AllDataAndRecorded,
        };
        ActivitySource.AddActivityListener(listener);
        await using var h = new Harness();
        var id = await h.SeedAsync();
        const string trace = "33333333333333333333333333333333";
        h.Pipeline.Behavior = (_, _) =>
        {
            Assert.NotNull(Activity.Current);
            Assert.Equal(ActivityKind.Consumer, Activity.Current.Kind);
            Assert.Equal(trace, Activity.Current.TraceId.ToString());
            using var cli = HrmTelemetry.Activities.StartActivity("hrm.cli.run");
            Assert.Equal(trace, cli!.TraceId.ToString());
            return Task.FromResult("done");
        };
        var evt = new WorkRequestCreatedEvent(Guid.NewGuid(), DateTime.UtcNow, "cost-007", id, "t")
        {
            TraceParent = "00-" + trace + "-4444444444444444-01",
        };
        var result = await h.Processor.ProcessAsync(
            new IncomingMessage(JsonSerializer.Serialize(evt), evt.EventId.ToString(), null),
            default
        );
        Assert.Equal(DeliveryAction.Ack, result.Action);
        Assert.Equal(1, h.Pipeline.Count);
    }

    public sealed class CountingPipeline : IWorkExecutionPipeline
    {
        private int _count;
        public int Count => Volatile.Read(ref _count);
        public Func<WorkRequest, CancellationToken, Task<string>>? Behavior { get; set; }

        public Task<string> ExecuteAsync(WorkRequest request, CancellationToken ct)
        {
            Interlocked.Increment(ref _count);
            return Behavior?.Invoke(request, ct) ?? Task.FromResult("done");
        }
    }

    /// <summary>Lỗi hạ tầng giả: GetAsync ném ngoại lệ <c>Failures</c> lần đầu (mô phỏng DB tạm sập).</summary>
    public sealed class FlakyRepository : IWorkRepository
    {
        private readonly IWorkRepository _inner;
        private readonly FlakyState _state;

        public FlakyRepository(IWorkRepository inner, FlakyState state)
        {
            _inner = inner;
            _state = state;
        }

        public async Task<WorkRequest?> GetAsync(Guid id, CancellationToken ct)
        {
            if (_state.TryFail())
                throw _state.Exception();
            var result = await _inner.GetAsync(id, ct);
            if (_state.AfterGet is { } hook)
                await hook();
            return result;
        }

        public Task AddAsync(WorkRequest entity, CancellationToken ct) =>
            _inner.AddAsync(entity, ct);

        public Task UpdateAsync(WorkRequest entity, CancellationToken ct) =>
            _inner.UpdateAsync(entity, ct);

        public Task AddRunAsync(AgentRun run, CancellationToken ct) => _inner.AddRunAsync(run, ct);

        public Task UpdateRunAsync(AgentRun run, CancellationToken ct) =>
            _inner.UpdateRunAsync(run, ct);

        public Task<(
            WorkRequestStatus Status,
            string? Summary,
            DateTime UpdatedUtc
        )?> GetStatusAsync(Guid id, CancellationToken ct) => _inner.GetStatusAsync(id, ct);

        public Task<WorkRequest?> GetByIdempotencyKeyAsync(string key, CancellationToken ct) =>
            _inner.GetByIdempotencyKeyAsync(key, ct);

        public Task<(IReadOnlyList<WorkRequest> Items, int Total)> ListAsync(
            WorkRequestStatus? status,
            int skip,
            int take,
            CancellationToken ct
        ) => _inner.ListAsync(status, skip, take, ct);

        public Task<IReadOnlyList<AgentRun>> GetRunsAsync(
            Guid workRequestId,
            CancellationToken ct
        ) => _inner.GetRunsAsync(workRequestId, ct);
    }

    public sealed class FlakyState
    {
        private int _remaining;
        public Func<Exception> Exception { get; set; } = () => new TimeoutException("db timeout");

        /// <summary>Chạy sau mỗi lần đọc thành công (test đua tranh: giữ cả hai bên lại sau khi cùng đọc một trạng thái).</summary>
        public Func<Task>? AfterGet { get; set; }

        public void FailNext(int times) => Interlocked.Exchange(ref _remaining, times);

        public bool TryFail()
        {
            while (true)
            {
                var current = Volatile.Read(ref _remaining);
                if (current <= 0)
                    return false;
                if (Interlocked.CompareExchange(ref _remaining, current - 1, current) == current)
                    return true;
            }
        }
    }

    private sealed class Harness : IAsyncDisposable
    {
        public ServiceProvider Services { get; }
        public CountingPipeline Pipeline { get; } = new();
        public FlakyState Flaky { get; } = new();
        public WorkMessageProcessor Processor { get; }
        public string DbName { get; } = Guid.NewGuid().ToString();

        public Harness(
            RabbitOptions? rabbit = null,
            Hrm.Application.Features.Projects.IRunAdmission? admission = null
        )
        {
            var services = new ServiceCollection();
            services.AddLogging();
            if (admission is not null)
                services.AddSingleton(admission);
            services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(DbName));
            services.AddScoped<WorkRepository>();
            services.AddScoped<IWorkRepository>(sp => new FlakyRepository(
                sp.GetRequiredService<WorkRepository>(),
                Flaky
            ));
            services.AddSingleton<RunCancellationRegistry>();
            services.AddScoped<RunWorkRequestHandler>();
            services.AddScoped<IInbox, EfInbox>();
            services.AddSingleton<IWorkExecutionPipeline>(Pipeline);
            Services = services.BuildServiceProvider();
            Processor = new WorkMessageProcessor(
                Services.GetRequiredService<IServiceScopeFactory>(),
                rabbit ?? new RabbitOptions(),
                NullLogger<WorkMessageProcessor>.Instance
            );
        }

        public async Task<Guid> SeedAsync(WorkRequestStatus status = WorkRequestStatus.Queued)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var w = new WorkRequest(Guid.NewGuid(), "t", "d");
            if (status != WorkRequestStatus.Queued)
                w.MarkRunning();
            if (status == WorkRequestStatus.Completed)
                w.MarkCompleted("ok");
            if (status == WorkRequestStatus.Failed)
                w.MarkFailed("x");
            db.WorkRequests.Add(w);
            await db.SaveChangesAsync();
            return w.Id;
        }

        public async Task<WorkRequest> GetAsync(Guid id)
        {
            using var scope = Services.CreateScope();
            return await scope
                .ServiceProvider.GetRequiredService<AppDbContext>()
                .WorkRequests.AsNoTracking()
                .SingleAsync(x => x.Id == id);
        }

        public async Task<bool> InboxHasAsync(Guid messageId)
        {
            using var scope = Services.CreateScope();
            return await scope
                .ServiceProvider.GetRequiredService<IInbox>()
                .HasProcessedAsync(messageId, WorkMessageProcessor.ConsumerName, default);
        }

        public ValueTask DisposeAsync() => Services.DisposeAsync();
    }

    private static IncomingMessage Message(Guid eventId, Guid workRequestId, int attempt = 0) =>
        new(
            JsonSerializer.Serialize(
                new WorkRequestCreatedEvent(eventId, DateTime.UtcNow, "corr", workRequestId, "t")
            ),
            eventId.ToString(),
            attempt == 0
                ? null
                : new Dictionary<string, object?> { [RetryPolicy.RetryHeader] = attempt }
        );

    [Fact]
    public async Task Message_hop_le_chay_dung_mot_lan_ack_va_ghi_Inbox()
    {
        await using var h = new Harness();
        var id = await h.SeedAsync();
        var eventId = Guid.NewGuid();

        var decision = await h.Processor.ProcessAsync(Message(eventId, id), default);

        Assert.Equal(DeliveryAction.Ack, decision.Action);
        Assert.Equal(1, h.Pipeline.Count);
        Assert.Equal(WorkRequestStatus.Completed, (await h.GetAsync(id)).Status);
        Assert.True(await h.InboxHasAsync(eventId));
    }

    [Fact]
    public async Task Gui_trung_cung_message_chi_xu_ly_mot_lan()
    {
        await using var h = new Harness();
        var id = await h.SeedAsync();
        var eventId = Guid.NewGuid();

        var first = await h.Processor.ProcessAsync(Message(eventId, id), default);
        var second = await h.Processor.ProcessAsync(Message(eventId, id), default);

        Assert.Equal(DeliveryAction.Ack, first.Action);
        Assert.Equal(DeliveryAction.Ack, second.Action);
        Assert.Equal("duplicate", second.Reason);
        Assert.Equal(1, h.Pipeline.Count);
    }

    [Fact]
    public async Task Cung_request_nhung_khac_EventId_van_khong_chay_lai_khi_da_xong()
    {
        // Ví dụ: sự kiện phát lại từ replay/reaper tới sau khi request đã Completed.
        await using var h = new Harness();
        var id = await h.SeedAsync();

        await h.Processor.ProcessAsync(Message(Guid.NewGuid(), id), default);
        var again = await h.Processor.ProcessAsync(Message(Guid.NewGuid(), id), default);

        Assert.Equal(DeliveryAction.Ack, again.Action);
        Assert.Equal(1, h.Pipeline.Count);
    }

    [Fact]
    public async Task Loi_tam_thoi_thu_lai_theo_backoff_10s_1m_10m_roi_vao_DLQ()
    {
        await using var h = new Harness();
        var id = await h.SeedAsync();
        h.Flaky.FailNext(int.MaxValue);
        var eventId = Guid.NewGuid();

        var d0 = await h.Processor.ProcessAsync(Message(eventId, id, attempt: 0), default);
        var d1 = await h.Processor.ProcessAsync(Message(eventId, id, attempt: 1), default);
        var d2 = await h.Processor.ProcessAsync(Message(eventId, id, attempt: 2), default);
        var d3 = await h.Processor.ProcessAsync(Message(eventId, id, attempt: 3), default);

        Assert.Equal(
            (DeliveryAction.Retry, 1, TimeSpan.FromSeconds(10)),
            (d0.Action, d0.NextAttempt, d0.Delay)
        );
        Assert.Equal(
            (DeliveryAction.Retry, 2, TimeSpan.FromMinutes(1)),
            (d1.Action, d1.NextAttempt, d1.Delay)
        );
        Assert.Equal(
            (DeliveryAction.Retry, 3, TimeSpan.FromMinutes(10)),
            (d2.Action, d2.NextAttempt, d2.Delay)
        );
        Assert.Equal(DeliveryAction.DeadLetter, d3.Action);
        Assert.Equal("Exhausted", d3.Kind);
        Assert.Contains("Gave up after 4 attempt(s)", d3.Reason);
        Assert.Equal(id, d3.WorkRequestId);
        Assert.False(await h.InboxHasAsync(eventId)); // chưa xong thì không ghi Inbox
        Assert.Equal(0, h.Pipeline.Count);
    }

    [Fact]
    public async Task Loi_tam_thoi_roi_het_thi_xu_ly_thanh_cong_o_lan_thu_ba()
    {
        await using var h = new Harness();
        var id = await h.SeedAsync();
        var eventId = Guid.NewGuid();

        h.Flaky.FailNext(1);
        var d0 = await h.Processor.ProcessAsync(Message(eventId, id, 0), default);
        h.Flaky.FailNext(1);
        var d1 = await h.Processor.ProcessAsync(Message(eventId, id, 1), default);
        var d2 = await h.Processor.ProcessAsync(Message(eventId, id, 2), default);

        Assert.Equal(DeliveryAction.Retry, d0.Action);
        Assert.Equal(DeliveryAction.Retry, d1.Action);
        Assert.Equal(DeliveryAction.Ack, d2.Action);
        Assert.Equal(1, h.Pipeline.Count);
        Assert.True(await h.InboxHasAsync(eventId));
    }

    [Fact]
    public async Task Loi_vinh_vien_vao_DLQ_ngay_khong_thu_lai()
    {
        await using var h = new Harness();
        var id = await h.SeedAsync();
        h.Flaky.Exception = () => new ArgumentException("dữ liệu sai");
        h.Flaky.FailNext(int.MaxValue);

        var decision = await h.Processor.ProcessAsync(
            Message(Guid.NewGuid(), id, attempt: 0),
            default
        );

        Assert.Equal(DeliveryAction.DeadLetter, decision.Action);
        Assert.Equal("Permanent", decision.Kind);
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("{}")]
    [InlineData("null")]
    public async Task Message_khong_doc_duoc_vao_DLQ_voi_ly_do(string body)
    {
        await using var h = new Harness();

        var decision = await h.Processor.ProcessAsync(
            new IncomingMessage(body, null, null),
            default
        );

        Assert.Equal(DeliveryAction.DeadLetter, decision.Action);
        Assert.Equal("Unreadable", decision.Kind);
        Assert.False(string.IsNullOrWhiteSpace(decision.Reason));
        Assert.Equal(0, h.Pipeline.Count);
    }

    [Fact]
    public async Task OnDeadLettered_danh_dau_WorkRequest_Failed_kem_ly_do()
    {
        await using var h = new Harness();
        var id = await h.SeedAsync();

        await h.Processor.OnDeadLetteredAsync(
            new DeliveryDecision(DeliveryAction.DeadLetter, "boom", "Exhausted", WorkRequestId: id)
        );

        var w = await h.GetAsync(id);
        Assert.Equal(WorkRequestStatus.Failed, w.Status);
        Assert.Contains("Dead-lettered: boom", w.Summary);
    }

    [Fact]
    public async Task Worker_tat_giua_luc_chay_thi_tra_message_ve_hang_doi_chu_khong_dead_letter()
    {
        await using var h = new Harness();
        var id = await h.SeedAsync();
        using var shutdown = new CancellationTokenSource();
        var started = new TaskCompletionSource();
        h.Pipeline.Behavior = async (_, token) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            return "never";
        };

        var task = h.Processor.ProcessAsync(Message(Guid.NewGuid(), id), shutdown.Token);
        await started.Task;
        shutdown.Cancel();
        var decision = await task;

        Assert.Equal(DeliveryAction.Requeue, decision.Action);
    }

    private sealed class DenyAdmission : Hrm.Application.Features.Projects.IRunAdmission
    {
        public Task<Hrm.Application.Features.Projects.AdmissionDecision> TryAdmitAsync(
            WorkRequest request,
            CancellationToken ct
        ) =>
            Task.FromResult(
                new Hrm.Application.Features.Projects.AdmissionDecision(false, "project limit")
            );
    }

    [Fact]
    public async Task Chua_toi_luot_vi_han_muc_dong_thoi_thi_Defer_khong_ghi_Inbox_va_khong_tinh_lan_thu()
    {
        await using var h = new Harness(admission: new DenyAdmission());
        var id = await h.SeedAsync();
        var eventId = Guid.NewGuid();

        var first = await h.Processor.ProcessAsync(Message(eventId, id), default);
        var headers = new Dictionary<string, object?> { [DeferPolicy.DeferHeader] = 3 };
        var later = await h.Processor.ProcessAsync(
            new IncomingMessage(Message(eventId, id).Body, eventId.ToString(), headers),
            default
        );

        Assert.Equal(DeliveryAction.Defer, first.Action);
        Assert.Equal(1, first.NextAttempt); // lần hoãn đầu
        Assert.Equal(TimeSpan.FromSeconds(10), first.Delay); // 2s → chọn mốc retry queue gần nhất không ngắn hơn
        Assert.Equal(DeliveryAction.Defer, later.Action);
        Assert.Equal(4, later.NextAttempt);
        Assert.Equal(TimeSpan.FromMinutes(1), later.Delay); // lần 4: 16s → mốc 1m
        Assert.False(await h.InboxHasAsync(eventId)); // chưa chạy thì chưa "đã xử lý"
        Assert.Equal(0, h.Pipeline.Count);
        Assert.Equal(WorkRequestStatus.Queued, (await h.GetAsync(id)).Status);
    }

    [Fact]
    public async Task Run_AI_that_bai_la_ket_qua_nghiep_vu_khong_retry_khong_DLQ()
    {
        await using var h = new Harness();
        var id = await h.SeedAsync();
        h.Pipeline.Behavior = (_, _) => throw new InvalidOperationException("CLI exit 1");

        var decision = await h.Processor.ProcessAsync(Message(Guid.NewGuid(), id), default);

        Assert.Equal(DeliveryAction.Ack, decision.Action);
        Assert.Equal(WorkRequestStatus.Failed, (await h.GetAsync(id)).Status);
        Assert.Equal(1, h.Pipeline.Count);
    }
}

public class InboxTests
{
    private static AppDbContext NewDb(string name) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(name).Options);

    [Fact]
    public async Task Danh_dau_lan_hai_tra_ve_false_va_phan_biet_theo_consumer()
    {
        var name = Guid.NewGuid().ToString();
        var id = Guid.NewGuid();

        await using (var db = NewDb(name))
        {
            var inbox = new EfInbox(db);
            Assert.False(await inbox.HasProcessedAsync(id, "a", default));
            Assert.True(await inbox.TryMarkProcessedAsync(id, "a", default));
            Assert.True(await inbox.HasProcessedAsync(id, "a", default));
            Assert.False(await inbox.TryMarkProcessedAsync(id, "a", default));
            Assert.True(await inbox.TryMarkProcessedAsync(id, "b", default)); // consumer khác độc lập
        }

        await using (var db2 = NewDb(name)) // context khác thấy cùng dữ liệu
            Assert.True(await new EfInbox(db2).HasProcessedAsync(id, "a", default));
    }

    [Fact]
    public async Task Purge_xoa_ban_ghi_qua_han_luu_giu()
    {
        var name = Guid.NewGuid().ToString();
        var time = new ManualTimeProvider();
        await using (var db = NewDb(name))
        {
            var inbox = new EfInbox(db, time);
            await inbox.TryMarkProcessedAsync(Guid.NewGuid(), "a", default);
        }

        time.Advance(TimeSpan.FromDays(10));
        await using (var db = NewDb(name))
        {
            var inbox = new EfInbox(db, time);
            await inbox.TryMarkProcessedAsync(Guid.NewGuid(), "a", default); // bản ghi mới
            Assert.Equal(1, await inbox.PurgeAsync(TimeSpan.FromDays(7), default));
        }
    }
}

public class WorkerSupportTests
{
    [Fact]
    public void Classifier_chi_coi_loi_chac_chan_lap_lai_la_vinh_vien()
    {
        Assert.Equal(FailureKind.Permanent, FailureClassifier.Classify(new JsonException("x")));
        Assert.Equal(
            FailureKind.Permanent,
            FailureClassifier.Classify(new ArgumentNullException("p"))
        );
        Assert.Equal(
            FailureKind.Permanent,
            FailureClassifier.Classify(new PermanentFailureException("x"))
        );
        Assert.Equal(
            FailureKind.Permanent,
            FailureClassifier.Classify(
                new InvalidOperationException(
                    "Cannot transition WorkRequest from Completed to Running."
                )
            )
        );
        Assert.Equal(
            FailureKind.Permanent,
            FailureClassifier.Classify(new AggregateException(new FormatException("x")))
        );

        Assert.Equal(FailureKind.Transient, FailureClassifier.Classify(new TimeoutException()));
        Assert.Equal(FailureKind.Transient, FailureClassifier.Classify(new IOException("net")));
        Assert.Equal(
            FailureKind.Transient,
            FailureClassifier.Classify(new InvalidOperationException("connection pool exhausted"))
        );
        Assert.Equal(FailureKind.Transient, FailureClassifier.Classify(new Exception("không rõ")));
    }

    [Fact]
    public async Task InFlightTracker_cho_den_khi_het_viec_hoac_het_han()
    {
        var tracker = new InFlightTracker();
        Assert.True(await tracker.WaitForDrainAsync(TimeSpan.FromMilliseconds(10))); // chưa có việc

        var a = tracker.Enter();
        var b = tracker.Enter();
        Assert.Equal(2, tracker.Count);
        Assert.False(await tracker.WaitForDrainAsync(TimeSpan.FromMilliseconds(50)));

        var waiting = tracker.WaitForDrainAsync(TimeSpan.FromSeconds(5));
        a.Dispose();
        a.Dispose(); // dispose hai lần không đếm trừ hai lần
        Assert.Equal(1, tracker.Count);
        Assert.False(waiting.IsCompleted);
        b.Dispose();
        Assert.True(await waiting);
    }

    [Fact]
    public void DefaultMaxAttempts_khop_voi_3_moc_backoff_cua_plan() =>
        Assert.Equal(RetryPolicy.DefaultMaxAttempts, new RabbitOptions().EffectiveMaxAttempts);

    [Fact]
    public void WorkerOptions_chan_gia_tri_vo_ly()
    {
        Assert.Equal(1, new WorkerOptions { MaxConcurrentRuns = 0 }.EffectiveMaxConcurrentRuns);
        Assert.Equal(64, new WorkerOptions { MaxConcurrentRuns = 1000 }.EffectiveMaxConcurrentRuns);
        Assert.Equal(TimeSpan.Zero, new WorkerOptions { ShutdownGraceSeconds = -5 }.ShutdownGrace);
    }
}
