using Hrm.Application.Abstractions.Messaging;

namespace Hrm.Infrastructure.Messaging.DeadLetter;

/// <summary>DLQ trong bộ nhớ: dùng khi <c>Messaging:Provider=InMemory</c> (dev/test không có broker).</summary>
public sealed class InMemoryDeadLetterQueue : IDeadLetterQueue
{
    private readonly object _gate = new();
    private readonly List<(DeadLetterEntry Entry, string Body)> _items = new();

    public void Add(
        string messageId,
        string body,
        string reason,
        string kind = "Permanent",
        int attempts = 1
    )
    {
        var entry = DeadLetterEntryMapper.From(
            messageId,
            null,
            null,
            new Dictionary<string, object?>
            {
                [RabbitTopology.DeadReasonHeader] = reason,
                [RabbitTopology.DeadKindHeader] = kind,
                [RabbitTopology.AttemptHeader] = attempts,
                [RabbitTopology.DeadUtcHeader] = DateTime.UtcNow.ToString("o"),
            },
            body
        );
        lock (_gate)
            _items.Add((entry, body));
    }

    public int Count
    {
        get
        {
            lock (_gate)
                return _items.Count;
        }
    }

    public Task<IReadOnlyList<DeadLetterEntry>> ListAsync(int max, CancellationToken ct)
    {
        lock (_gate)
            return Task.FromResult<IReadOnlyList<DeadLetterEntry>>(
                _items.Take(Math.Max(1, max)).Select(i => i.Entry).ToList()
            );
    }

    public Task<IDeadLetterMessage?> TakeAsync(string messageId, CancellationToken ct)
    {
        lock (_gate)
        {
            foreach (var item in _items)
            {
                if (item.Entry.MessageId == messageId)
                    return Task.FromResult<IDeadLetterMessage?>(
                        new Message(this, item.Entry, item.Body)
                    );
            }
        }
        return Task.FromResult<IDeadLetterMessage?>(null);
    }

    private sealed class Message : IDeadLetterMessage
    {
        private readonly InMemoryDeadLetterQueue _owner;

        public Message(InMemoryDeadLetterQueue owner, DeadLetterEntry entry, string body)
        {
            _owner = owner;
            Entry = entry;
            Body = body;
        }

        public DeadLetterEntry Entry { get; }
        public string Body { get; }

        public Task AckAsync(CancellationToken ct)
        {
            lock (_owner._gate)
                _owner._items.RemoveAll(i => i.Entry.MessageId == Entry.MessageId);
            return Task.CompletedTask;
        }

        public Task RequeueAsync(CancellationToken ct) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
