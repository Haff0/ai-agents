using Hrm.Application.Abstractions.Messaging;

namespace Hrm.Tests.Messaging;

/// <summary>Đồng hồ do test điều khiển (thay cho chờ thật khi kiểm tra backoff, lease hết hạn...).</summary>
public sealed class ManualTimeProvider : TimeProvider
{
    private DateTimeOffset _now;

    public ManualTimeProvider(DateTimeOffset? start = null) =>
        _now = start ?? new DateTimeOffset(2026, 10, 10, 0, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan delta) => _now += delta;
}

/// <summary>Publisher giả: bật/tắt "broker", đánh dấu message "độc" (không định tuyến được), ghi lại những gì đã gửi.</summary>
public sealed class ScriptedPublisher : IMessagePublisher
{
    private readonly object _gate = new();
    private readonly List<OutboundMessage> _sent = new();
    private int _attempts;

    public bool BrokerUp { get; set; } = true;
    public HashSet<Guid> Unroutable { get; } = new();
    public TimeSpan Latency { get; set; } = TimeSpan.Zero;

    public int Attempts => Volatile.Read(ref _attempts);

    public IReadOnlyList<OutboundMessage> Sent
    {
        get
        {
            lock (_gate)
                return _sent.ToArray();
        }
    }

    public async Task PublishAsync(OutboundMessage message, CancellationToken ct)
    {
        Interlocked.Increment(ref _attempts);
        if (Latency > TimeSpan.Zero)
            await Task.Delay(Latency, ct);
        if (!BrokerUp)
            throw new EventPublishException(PublishFailureKind.BrokerUnavailable, "broker down");
        if (Unroutable.Contains(message.MessageId))
            throw new EventPublishException(PublishFailureKind.Unroutable, "no queue bound");
        lock (_gate)
            _sent.Add(message);
    }
}
