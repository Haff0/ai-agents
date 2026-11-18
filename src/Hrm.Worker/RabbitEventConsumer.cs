using System.Text;
using System.Text.Json;
using Hrm.Application.Abstractions.Audit;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.WorkRequests.Lifecycle;
using Hrm.Contracts.Events;
using Hrm.Infrastructure.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Hrm.Worker.Consumers;

/// <summary>
/// Consumer RabbitMQ của Worker: ack thủ công, prefetch = <c>Worker:MaxConcurrentRuns</c>, retry theo TTL queue,
/// DLQ kèm lý do, tắt êm (dừng nhận → chờ run tới hạn → trả message về hàng đợi).
/// Quyết định cho từng message nằm ở <see cref="WorkMessageProcessor"/>; lớp này chỉ chuyển quyết định thành thao tác AMQP.
/// Thứ tự luôn là "publish có confirm trước, ack bản gốc sau": mọi lỗi giữa chừng chỉ gây giao lại, không gây mất message.
/// </summary>
public sealed class RabbitEventConsumer : BackgroundService
{
    private static readonly string[] BrokerManagedHeaderPrefixes =
    {
        "x-death",
        "x-first-death",
        "x-last-death",
    };

    private readonly ILogger<RabbitEventConsumer> _logger;
    private readonly RabbitOptions _rabbit;
    private readonly WorkerOptions _worker;
    private readonly RabbitConnectionFactory _factory;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly WorkMessageProcessor _processor;
    private readonly WorkerStatus _status;
    private readonly InFlightTracker _inFlight = new();
    private readonly CancellationTokenSource _runAbort = new();

    private IConnection? _conn;
    private IChannel? _ch;
    private IChannel? _cancelCh;
    private RabbitPublishChannel? _publisher;
    private string? _consumerTag;
    private volatile bool _draining;

    public RabbitEventConsumer(
        ILogger<RabbitEventConsumer> logger,
        RabbitOptions rabbit,
        WorkerOptions worker,
        RabbitConnectionFactory factory,
        IServiceScopeFactory scopeFactory,
        WorkMessageProcessor processor,
        WorkerStatus status
    )
    {
        _logger = logger;
        _rabbit = rabbit;
        _worker = worker;
        _factory = factory;
        _scopeFactory = scopeFactory;
        _processor = processor;
        _status = status;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Preflight (plan 017) chặn nhận job khi thiếu mọi AI CLI hoặc workspace không ghi được: không kết nối Rabbit,
        // job ở lại hàng đợi cho Worker khác/đến khi được sửa. Heartbeat tiếp tục báo "unhealthy" kèm lý do.
        if (_status.BlockedReason is { } blockedReason)
        {
            _logger.LogError("Worker KHÔNG nhận job: {Reason}", blockedReason);
            return;
        }

        var concurrency = _worker.EffectiveMaxConcurrentRuns;
        await StartConsumerAsync(concurrency, stoppingToken);
        await StartCancelListenerAsync(stoppingToken);

        _status.IsConsuming = true;
        _logger.LogInformation(
            "Rabbit consumer started. exchange={Exchange} queue={Queue} key={Key} prefetch={Prefetch} maxAttempts={MaxAttempts}",
            _rabbit.Exchange,
            _rabbit.Queue,
            _rabbit.RoutingKey,
            concurrency,
            _rabbit.EffectiveMaxAttempts
        );

        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException) { }
        finally
        {
            _status.IsConsuming = false;
            await DrainAsync();
        }
    }

    /// <summary>Kết nối, khai báo topology, đặt prefetch và bắt đầu nhận job (ack thủ công).</summary>
    private async Task StartConsumerAsync(int concurrency, CancellationToken stoppingToken)
    {
        _conn = await _factory.CreateConnectionAsync(_rabbit, concurrency, stoppingToken);
        _ch = await _conn.CreateChannelAsync(cancellationToken: stoppingToken);

        await RabbitTopology.DeclareAsync(_ch, _rabbit, stoppingToken);
        // prefetch = số run chạy đồng thời: không giữ trước việc mà mình chưa chạy được → Worker khác nhận được.
        await _ch.BasicQosAsync(
            0,
            (ushort)concurrency,
            global: false,
            cancellationToken: stoppingToken
        );

        _publisher = new RabbitPublishChannel(
            _rabbit,
            "hrm-worker-publisher",
            declareTopology: false,
            _logger
        );

        var consumer = new AsyncEventingBasicConsumer(_ch);
        consumer.ReceivedAsync += OnMessageAsync;
        _consumerTag = await _ch.BasicConsumeAsync(
            _rabbit.Queue,
            autoAck: false,
            consumer: consumer,
            cancellationToken: stoppingToken
        );
    }

    /// <summary>Kênh + queue riêng (mỗi worker một queue tạm) để sự kiện huỷ không bị chặn sau job đang chạy.</summary>
    private async Task StartCancelListenerAsync(CancellationToken stoppingToken)
    {
        _cancelCh = await _conn!.CreateChannelAsync(cancellationToken: stoppingToken);
        await _cancelCh.ExchangeDeclareAsync(
            _rabbit.Exchange,
            ExchangeType.Topic,
            durable: true,
            autoDelete: false,
            cancellationToken: stoppingToken
        );
        var cancelQueue = (
            await _cancelCh.QueueDeclareAsync(
                queue: "",
                durable: false,
                exclusive: true,
                autoDelete: true,
                cancellationToken: stoppingToken
            )
        ).QueueName;
        await _cancelCh.QueueBindAsync(
            cancelQueue,
            _rabbit.Exchange,
            _rabbit.CancelRoutingKey,
            cancellationToken: stoppingToken
        );
        var cancelConsumer = new AsyncEventingBasicConsumer(_cancelCh);
        cancelConsumer.ReceivedAsync += OnCancelAsync;
        await _cancelCh.BasicConsumeAsync(
            cancelQueue,
            autoAck: true,
            consumer: cancelConsumer,
            cancellationToken: stoppingToken
        );
    }

    /// <summary>Tắt êm: ngừng nhận message mới, chờ run đang chạy tới hạn ShutdownGraceSeconds, rồi huỷ và trả message về hàng đợi.</summary>
    private async Task DrainAsync()
    {
        _draining = true;
        try
        {
            if (_ch is not null && _consumerTag is not null)
                await _ch.BasicCancelAsync(_consumerTag);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Không huỷ được consumer khi tắt; tiếp tục chờ run đang chạy.");
        }

        var grace = _worker.ShutdownGrace;
        _logger.LogInformation(
            "Worker đang tắt: chờ {Count} run đang chạy tối đa {Grace}.",
            _inFlight.Count,
            grace
        );
        if (!await _inFlight.WaitForDrainAsync(grace))
        {
            _logger.LogWarning(
                "Hết hạn chờ tắt êm: huỷ {Count} run còn lại, message sẽ trả về hàng đợi.",
                _inFlight.Count
            );
            _runAbort.Cancel();
            await _inFlight.WaitForDrainAsync(TimeSpan.FromSeconds(30));
        }

        await CloseAsync();
    }

    private async Task CloseAsync()
    {
        try
        {
            if (_cancelCh is not null)
                await _cancelCh.CloseAsync();
        }
        catch
        { /* đang đóng */
        }
        try
        {
            if (_ch is not null)
                await _ch.CloseAsync();
        }
        catch
        { /* đang đóng */
        }
        try
        {
            if (_publisher is not null)
                await _publisher.DisposeAsync();
        }
        catch
        { /* đang đóng */
        }
        try
        {
            if (_conn is not null)
                await _conn.CloseAsync();
        }
        catch
        { /* đang đóng */
        }
    }

    private async Task OnCancelAsync(object sender, BasicDeliverEventArgs ea)
    {
        try
        {
            var evt = JsonSerializer.Deserialize<WorkRequestCancelRequestedEvent>(
                Encoding.UTF8.GetString(ea.Body.ToArray()),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true }
            );
            if (evt is null)
                return;

            _logger.LogInformation("Cancel requested. WorkRequestId={Id}", evt.WorkRequestId);
            using var scope = _scopeFactory.CreateScope();
            // Dựng context tenant từ message TRƯỚC mọi truy vấn (plan 015): handler chỉ thấy dữ liệu của tenant này.
            scope
                .ServiceProvider.GetService<ITenantContextAccessor>()
                ?.UseMessageTenant(evt.TenantId);
            if (scope.ServiceProvider.GetService<AuditContext>() is { } audit)
                audit.CorrelationId = evt.CorrelationId;
            await scope
                .ServiceProvider.GetRequiredService<HandleCancelRequestedHandler>()
                .HandleAsync(evt.WorkRequestId, _runAbort.Token);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to handle cancel message.");
        }
    }

    private async Task OnMessageAsync(object sender, BasicDeliverEventArgs ea)
    {
        if (_draining)
        {
            // Message đã tới client trước khi consumer kịp huỷ: trả lại ngay, không bắt đầu việc mới.
            await NackRequeueAsync(ea.DeliveryTag);
            return;
        }

        using var inFlight = _inFlight.Enter();
        try
        {
            var body = ea.Body.ToArray();
            var incoming = new IncomingMessage(
                Encoding.UTF8.GetString(body),
                ea.BasicProperties.MessageId,
                ea.BasicProperties.Headers
            );
            var decision = await _processor.ProcessAsync(incoming, _runAbort.Token);
            await ApplyAsync(ea, body, decision);
        }
        catch (Exception ex)
        {
            // Không ack: broker sẽ giao lại. Nghỉ một chút để lỗi dai dẳng (vd. không publish được DLQ) không thành vòng lặp nóng.
            _logger.LogError(
                ex,
                "Lỗi khi xử lý/chuyển tiếp message {MessageId}; trả về hàng đợi.",
                ea.BasicProperties.MessageId
            );
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(1), _runAbort.Token);
            }
            catch (OperationCanceledException) { }
            await NackRequeueAsync(ea.DeliveryTag);
        }
    }

    private async Task ApplyAsync(BasicDeliverEventArgs ea, byte[] body, DeliveryDecision decision)
    {
        switch (decision.Action)
        {
            case DeliveryAction.Ack:
                await _ch!.BasicAckAsync(ea.DeliveryTag, multiple: false);
                break;

            case DeliveryAction.Requeue:
                _logger.LogInformation(
                    "Trả message {MessageId} về hàng đợi: {Reason}",
                    ea.BasicProperties.MessageId,
                    decision.Reason
                );
                await NackRequeueAsync(ea.DeliveryTag);
                break;

            case DeliveryAction.Retry:
                _logger.LogWarning(
                    "Thử lại message {MessageId} lần {Attempt} sau {Delay}: {Reason}",
                    ea.BasicProperties.MessageId,
                    decision.NextAttempt + 1,
                    decision.Delay,
                    decision.Reason
                );
                await RepublishDelayedAsync(ea, body, decision, RetryPolicy.RetryHeader);
                break;

            case DeliveryAction.Defer:
                // Chưa tới lượt (hạn mức đồng thời của project/tenant, plan 015): không phải lỗi, không tính một lần thử và
                // không bao giờ vào DLQ. Đưa xuống cuối hàng đợi qua retry queue (không giữ chỗ prefetch) để request của
                // tenant khác phía sau được xử lý.
                _logger.LogInformation(
                    "WorkRequest {Id} chờ slot đồng thời (giới hạn project/tenant); hoãn {Delay} (lần {Count}).",
                    decision.WorkRequestId,
                    decision.Delay,
                    decision.NextAttempt
                );
                await RepublishDelayedAsync(ea, body, decision, DeferPolicy.DeferHeader);
                break;

            case DeliveryAction.DeadLetter:
                await DeadLetterAsync(ea, body, decision);
                break;
        }
    }

    /// <summary>Phát lại message lên retry queue theo độ trễ của quyết định (header đếm lần thử/hoãn được cập nhật) rồi ack bản gốc.</summary>
    private async Task RepublishDelayedAsync(
        BasicDeliverEventArgs ea,
        byte[] body,
        DeliveryDecision decision,
        string counterHeader
    )
    {
        var props = CopyProperties(
            ea,
            new Dictionary<string, object?> { [counterHeader] = decision.NextAttempt }
        );
        await _publisher!.PublishAsync(
            _rabbit.RetryExchange,
            _rabbit.RetryQueueName(decision.Delay),
            props,
            body,
            mandatory: true,
            CancellationToken.None
        );
        await _ch!.BasicAckAsync(ea.DeliveryTag, multiple: false);
    }

    private async Task DeadLetterAsync(
        BasicDeliverEventArgs ea,
        byte[] body,
        DeliveryDecision decision
    )
    {
        var attempt = RetryPolicy.AttemptOf(ea.BasicProperties.Headers);
        // Header MessageId có thể thiếu trên message hỏng: sinh ID để admin có thể discard/replay được.
        var deadMessageId = string.IsNullOrWhiteSpace(ea.BasicProperties.MessageId)
            ? Guid.NewGuid().ToString("D")
            : ea.BasicProperties.MessageId;
        var props = CopyProperties(
            ea,
            new Dictionary<string, object?>
            {
                [RabbitTopology.DeadReasonHeader] = Truncate(decision.Reason, 1000),
                [RabbitTopology.DeadKindHeader] = decision.Kind,
                [RabbitTopology.DeadUtcHeader] = DateTime.UtcNow.ToString("o"),
                [RabbitTopology.OriginalRoutingKeyHeader] = ea.RoutingKey,
                [RetryPolicy.RetryHeader] = attempt,
            },
            deadMessageId
        );
        // Default exchange + tên queue = đẩy thẳng vào DLQ (đã khai báo ở RabbitTopology).
        await _publisher!.PublishAsync(
            string.Empty,
            _rabbit.DeadLetterQueue,
            props,
            body,
            mandatory: true,
            CancellationToken.None
        );
        _logger.LogError(
            "Message {MessageId} vào DLQ {Queue} ({Kind}): {Reason}",
            ea.BasicProperties.MessageId,
            _rabbit.DeadLetterQueue,
            decision.Kind,
            decision.Reason
        );
        await _processor.OnDeadLetteredAsync(decision);
        await _ch!.BasicAckAsync(ea.DeliveryTag, multiple: false);
    }

    /// <summary>Header do broker tự thêm (x-death...) không được chép sang bản phát lại.</summary>
    private static bool IsBrokerManaged(string key) =>
        BrokerManagedHeaderPrefixes.Any(p => key.StartsWith(p, StringComparison.Ordinal));

    private static BasicProperties CopyProperties(
        BasicDeliverEventArgs ea,
        Dictionary<string, object?> overrides,
        string? messageId = null
    )
    {
        var headers = new Dictionary<string, object?>();
        if (ea.BasicProperties.Headers is { } existing)
        {
            foreach (var (key, value) in existing.Where(h => !IsBrokerManaged(h.Key)))
                headers[key] = value;
        }
        foreach (var (key, value) in overrides)
            headers[key] = value;

        return new BasicProperties
        {
            Persistent = true,
            ContentType = ea.BasicProperties.ContentType ?? "application/json",
            MessageId = messageId ?? ea.BasicProperties.MessageId,
            CorrelationId = ea.BasicProperties.CorrelationId,
            Type = ea.BasicProperties.Type,
            Headers = headers,
        };
    }

    private async Task NackRequeueAsync(ulong deliveryTag)
    {
        try
        {
            if (_ch is { IsOpen: true })
                await _ch.BasicNackAsync(deliveryTag, multiple: false, requeue: true);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Không nack được delivery {Tag}; broker sẽ giao lại khi kênh đóng.",
                deliveryTag
            );
        }
    }

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max];

    public override void Dispose()
    {
        _runAbort.Dispose();
        base.Dispose();
    }
}
