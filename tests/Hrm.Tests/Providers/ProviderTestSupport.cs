using System.Threading.Channels;
using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Providers;
using Hrm.Application.Abstractions.Routing;
using Hrm.Infrastructure.Providers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Providers;

internal static class ProviderTestSupport
{
    public static ProviderPolicy Policy() =>
        new()
        {
            BaseDelaySeconds = 2,
            MaxDelaySeconds = 10,
            MaxWaitSeconds = 1800,
        };

    public static ProviderPolicyRegistry Registry(ProviderPolicy? policy = null) =>
        new(
            Options.Create(
                new ProviderResilienceOptions
                {
                    Policies = new() { ["claude"] = policy ?? Policy() },
                }
            )
        );

    public static RoutingDecision Decision(
        ModelTier tier = ModelTier.T2,
        string cli = "claude",
        string model = "model",
        ProjectRoutingPolicy? policy = null
    ) => new(tier, RoutingSource.Rule, model, cli, [], null, 5, policy);

    public static AiCliResult Result(
        int exit = 0,
        string stderr = "",
        string stdout = "",
        bool timeout = false
    ) => new(exit, stdout, stderr, timeout, TimeSpan.FromMilliseconds(10), false);

    public static AiCliRequest Request() =>
        new("claude", "model", "prompt", System.IO.Path.GetTempPath(), TimeSpan.FromMinutes(1));

    public static ServiceProvider Defaults()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddProviderResilience(new ConfigurationBuilder().Build());
        return services.BuildServiceProvider();
    }

    public static ProviderResilience Coordinator(
        ProviderPolicyRegistry registry,
        TimeProvider time,
        IProviderFallbackRouter? fallback = null
    ) => new(registry, fallback ?? new NoFallback(), time, NullLogger<ProviderResilience>.Instance);

    public sealed class NoFallback : IProviderFallbackRouter
    {
        public RoutingDecision? Next(
            RoutingDecision primary,
            RoutingDecision current,
            IReadOnlySet<string> visited
        ) => null;
    }
}

internal sealed class ManualProviderTime : TimeProvider
{
    private readonly object _sync = new();
    private readonly List<ManualTimer> _timers = [];
    private long _ticks;
    private readonly Channel<TimeSpan> _scheduled = Channel.CreateUnbounded<TimeSpan>();

    public override DateTimeOffset GetUtcNow()
    {
        lock (_sync)
            return new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero).AddTicks(_ticks);
    }

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp()
    {
        lock (_sync)
            return _ticks;
    }

    public Task<TimeSpan> NextDelayAsync() =>
        _scheduled.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

    public override ITimer CreateTimer(
        TimerCallback callback,
        object? state,
        TimeSpan dueTime,
        TimeSpan period
    )
    {
        var timer = new ManualTimer(this, callback, state);
        lock (_sync)
            _timers.Add(timer);
        timer.Change(dueTime, period);
        return timer;
    }

    public void Advance(TimeSpan amount)
    {
        List<ManualTimer> due;
        lock (_sync)
        {
            _ticks += amount.Ticks;
            due = _timers.Where(t => t.Due is { } at && at <= _ticks).ToList();
            foreach (var timer in due)
                timer.Due = timer.Period is { } period ? _ticks + period : null;
        }
        foreach (var timer in due)
            timer.Callback(timer.State);
    }

    private sealed class ManualTimer(ManualProviderTime time, TimerCallback callback, object? state)
        : ITimer
    {
        public TimerCallback Callback => callback;
        public object? State => state;
        public long? Due;
        public long? Period;
        private bool _disposed;

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (time._sync)
            {
                if (_disposed)
                    return false;
                Due = dueTime == Timeout.InfiniteTimeSpan ? null : time._ticks + dueTime.Ticks;
                Period = period == Timeout.InfiniteTimeSpan ? null : period.Ticks;
                if (Due is not null)
                    time._scheduled.Writer.TryWrite(dueTime);
                return true;
            }
        }

        public void Dispose()
        {
            lock (time._sync)
            {
                _disposed = true;
                Due = null;
                time._timers.Remove(this);
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
