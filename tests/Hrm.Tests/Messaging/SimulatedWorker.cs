using System.Collections.Concurrent;
using Hrm.Application.Abstractions;
using Hrm.Application.Abstractions.Leasing;
using Hrm.Application.Abstractions.Messaging;
using Hrm.Application.Features.WorkRequests.Lifecycle;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Leasing;
using Hrm.Infrastructure.Messaging;
using Hrm.Infrastructure.Messaging.Inbox;
using Hrm.Infrastructure.Messaging.Outbox;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Repositories;
using Hrm.Worker.Consumers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hrm.Tests.Messaging;

/// <summary>Pipeline giả đếm số lần chạy theo từng WorkRequest (để kiểm chứng "đúng một lần").</summary>
public sealed class ExecutionLedger : IWorkExecutionPipeline
{
    private readonly ConcurrentDictionary<Guid, int> _runs = new();
    private readonly ConcurrentDictionary<Guid, string> _byWorker = new();

    public TimeSpan Delay { get; set; } = TimeSpan.FromMilliseconds(5);

    public IReadOnlyDictionary<Guid, int> Runs => _runs;

    public int TotalRuns => _runs.Values.Sum();

    public async Task<string> ExecuteAsync(WorkRequest request, CancellationToken ct)
    {
        _runs.AddOrUpdate(request.Id, 1, (_, n) => n + 1);
        _byWorker[request.Id] = request.LeaseOwner ?? "?";
        if (Delay > TimeSpan.Zero)
            await Task.Delay(Delay, ct);
        return "done";
    }

    public IReadOnlyDictionary<string, int> RunsPerWorker() =>
        _byWorker.Values.GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
}

/// <summary>
/// Một "tiến trình Worker" thu nhỏ: container DI riêng (DbContext, registry huỷ, định danh lease riêng) nhưng dùng chung
/// DB và pipeline với các Worker khác — đúng cấu trúc khi chạy nhiều Worker thật, trừ lớp AMQP.
/// </summary>
public sealed class SimulatedWorker : IAsyncDisposable
{
    public string Owner { get; }
    public ServiceProvider Services { get; }
    public WorkMessageProcessor Processor { get; }

    public SimulatedWorker(
        string owner,
        Action<IServiceCollection> addDatabase,
        IWorkExecutionPipeline pipeline,
        RabbitOptions? rabbit = null,
        double leaseSeconds = 30
    )
    {
        Owner = owner;
        var services = new ServiceCollection();
        services.AddLogging();
        addDatabase(services);
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<IWorkRepository, WorkRepository>();
        services.AddScoped<IEventOutbox, EfEventOutbox>();
        services.AddSingleton<RunCancellationRegistry>();
        services.AddSingleton(new LeaseOptions { OwnerId = owner, LeaseSeconds = leaseSeconds });
        services.AddSingleton<IWorkLeaseStore, WorkLeaseStore>();
        services.AddScoped<RunWorkRequestHandler>();
        services.AddScoped<IInbox, EfInbox>();
        services.AddSingleton(pipeline);
        Services = services.BuildServiceProvider();

        Processor = new WorkMessageProcessor(
            Services.GetRequiredService<IServiceScopeFactory>(),
            rabbit ?? new RabbitOptions(),
            NullLogger<WorkMessageProcessor>.Instance
        );
    }

    public IWorkLeaseStore LeaseStore => Services.GetRequiredService<IWorkLeaseStore>();

    public ValueTask DisposeAsync() => Services.DisposeAsync();
}
