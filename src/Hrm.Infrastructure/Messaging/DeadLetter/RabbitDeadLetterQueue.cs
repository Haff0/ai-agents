using System.Text;
using Hrm.Application.Abstractions.Messaging;
using RabbitMQ.Client;

namespace Hrm.Infrastructure.Messaging.DeadLetter;

/// <summary>
/// Đọc/xử lý queue DLQ trên RabbitMQ cho công cụ quản trị. AMQP không có "peek" nên xem trước = lấy rồi trả lại
/// (nack requeue); mỗi thao tác dùng kết nối riêng ngắn hạn vì đây là đường quản trị, hiếm khi gọi.
/// </summary>
public sealed class RabbitDeadLetterQueue : IDeadLetterQueue
{
    private const int MaxScan = 1000;
    private readonly RabbitOptions _options;

    public RabbitDeadLetterQueue(RabbitOptions options) => _options = options;

    public async Task<IReadOnlyList<DeadLetterEntry>> ListAsync(int max, CancellationToken ct)
    {
        var (conn, ch) = await OpenAsync(ct);
        await using (conn)
        await using (ch)
        {
            var entries = new List<DeadLetterEntry>();
            ulong? lastTag = null;
            for (var i = 0; i < Math.Max(1, max); i++)
            {
                var got = await ch.BasicGetAsync(_options.DeadLetterQueue, autoAck: false, ct);
                if (got is null)
                    break;
                entries.Add(ToEntry(got));
                lastTag = got.DeliveryTag;
            }

            // Trả lại tất cả (multiple) để DLQ nguyên vẹn.
            if (lastTag is { } tag)
                await ch.BasicNackAsync(tag, multiple: true, requeue: true, ct);
            return entries;
        }
    }

    public async Task<IDeadLetterMessage?> TakeAsync(string messageId, CancellationToken ct)
    {
        var (conn, ch) = await OpenAsync(ct);
        try
        {
            var skipped = new List<ulong>();
            BasicGetResult? found = null;
            for (var i = 0; i < MaxScan; i++)
            {
                var got = await ch.BasicGetAsync(_options.DeadLetterQueue, autoAck: false, ct);
                if (got is null)
                    break;
                if (
                    string.Equals(
                        got.BasicProperties.MessageId,
                        messageId,
                        StringComparison.Ordinal
                    )
                )
                {
                    found = got;
                    break;
                }
                skipped.Add(got.DeliveryTag);
            }

            foreach (var tag in skipped)
                await ch.BasicNackAsync(tag, multiple: false, requeue: true, ct);

            if (found is null)
            {
                await ch.DisposeAsync();
                await conn.DisposeAsync();
                return null;
            }

            return new Message(
                conn,
                ch,
                found.DeliveryTag,
                ToEntry(found),
                Encoding.UTF8.GetString(found.Body.ToArray())
            );
        }
        catch
        {
            await ch.DisposeAsync();
            await conn.DisposeAsync();
            throw;
        }
    }

    private async Task<(IConnection Connection, IChannel Channel)> OpenAsync(CancellationToken ct)
    {
        IConnection? conn = null;
        try
        {
            var factory = new ConnectionFactory
            {
                HostName = _options.Host,
                Port = _options.Port,
                UserName = _options.User,
                Password = _options.Pass,
                VirtualHost = _options.VHost,
                RequestedConnectionTimeout = _options.PublishConfirmTimeout,
            };
            conn = await factory.CreateConnectionAsync("hrm-dlq-admin", ct);
            var ch = await conn.CreateChannelAsync(cancellationToken: ct);
            // Tồn tại kể cả khi chưa từng có message lỗi nào (idempotent).
            await ch.QueueDeclareAsync(
                _options.DeadLetterQueue,
                durable: true,
                exclusive: false,
                autoDelete: false,
                cancellationToken: ct
            );
            return (conn, ch);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (conn is not null)
                await conn.DisposeAsync();
            throw new DeadLetterQueueUnavailableException(
                $"Không truy cập được DLQ '{_options.DeadLetterQueue}' trên RabbitMQ {_options.Host}:{_options.Port}: {ex.Message}",
                ex
            );
        }
    }

    private static DeadLetterEntry ToEntry(BasicGetResult got) =>
        DeadLetterEntryMapper.From(
            got.BasicProperties.MessageId,
            got.BasicProperties.CorrelationId,
            got.BasicProperties.Type,
            got.BasicProperties.Headers,
            Encoding.UTF8.GetString(got.Body.ToArray())
        );

    private sealed class Message : IDeadLetterMessage
    {
        private readonly IConnection _conn;
        private readonly IChannel _ch;
        private readonly ulong _tag;

        public Message(IConnection conn, IChannel ch, ulong tag, DeadLetterEntry entry, string body)
        {
            _conn = conn;
            _ch = ch;
            _tag = tag;
            Entry = entry;
            Body = body;
        }

        public DeadLetterEntry Entry { get; }
        public string Body { get; }

        public Task AckAsync(CancellationToken ct) =>
            _ch.BasicAckAsync(_tag, multiple: false, ct).AsTask();

        public Task RequeueAsync(CancellationToken ct) =>
            _ch.BasicNackAsync(_tag, multiple: false, requeue: true, ct).AsTask();

        // Message chưa ack khi đóng kênh sẽ tự quay về DLQ.
        public async ValueTask DisposeAsync()
        {
            try
            {
                await _ch.DisposeAsync();
            }
            catch
            { /* đã đóng */
            }
            try
            {
                await _conn.DisposeAsync();
            }
            catch
            { /* đã đóng */
            }
        }
    }
}
