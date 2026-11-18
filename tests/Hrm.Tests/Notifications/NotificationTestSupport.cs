using System.Net;
using Hrm.Application.Abstractions.Notifications;
using Hrm.Domain.Notifications;
using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Notifications;
using Hrm.Infrastructure.Persistence;
using Hrm.Tests.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Tests.Notifications;

/// <summary>HttpClientFactory giả trả về một HttpClient dùng chung handler cho trước (không huỷ handler).</summary>
public sealed class FakeHttpClientFactory : IHttpClientFactory
{
    private readonly HttpMessageHandler _handler;

    public FakeHttpClientFactory(HttpMessageHandler handler) => _handler = handler;

    public HttpClient CreateClient(string name) =>
        new(_handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
}

/// <summary>Receiver giả: ghi lại mọi request (đã đọc body) và trả lời theo <see cref="Responder"/>.</summary>
public sealed class RecordingHandler : HttpMessageHandler
{
    public sealed record Call(
        HttpMethod Method,
        Uri Url,
        IReadOnlyDictionary<string, string> Headers,
        byte[] Body
    )
    {
        public string BodyText => System.Text.Encoding.UTF8.GetString(Body);

        public string? Header(string name) => Headers.TryGetValue(name, out var v) ? v : null;
    }

    private readonly object _gate = new();
    private readonly List<Call> _calls = new();

    public Func<
        HttpRequestMessage,
        CancellationToken,
        Task<HttpResponseMessage>
    > Responder
    { get; set; } =
        (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));

    public IReadOnlyList<Call> Calls
    {
        get
        {
            lock (_gate)
                return _calls.ToArray();
        }
    }

    public RecordingHandler Always(HttpStatusCode status)
    {
        Responder = (_, _) => Task.FromResult(new HttpResponseMessage(status));
        return this;
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken
    )
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in request.Headers)
            headers[h.Key] = string.Join(",", h.Value);
        byte[] body = Array.Empty<byte>();
        if (request.Content is not null)
        {
            foreach (var h in request.Content.Headers)
                headers[h.Key] = string.Join(",", h.Value);
            body = await request.Content.ReadAsByteArrayAsync(cancellationToken);
        }

        lock (_gate)
            _calls.Add(new Call(request.Method, request.RequestUri!, headers, body));
        return await Responder(request, cancellationToken);
    }
}

/// <summary>Sender kịch bản: trả kết quả đặt trước, hoặc chờ tới khi test cho phép (mô phỏng receiver chậm/process chết).</summary>
public sealed class ScriptedSender : INotificationSender
{
    public Func<
        NotificationDelivery,
        NotificationSubscription,
        CancellationToken,
        Task<SendResult>
    > Behavior
    { get; set; } = (_, _, _) => Task.FromResult(SendResult.Delivered(200));

    private int _calls;
    public int Calls => Volatile.Read(ref _calls);

    public Task<SendResult> SendAsync(
        NotificationDelivery delivery,
        NotificationSubscription subscription,
        CancellationToken ct
    )
    {
        Interlocked.Increment(ref _calls);
        return Behavior(delivery, subscription, ct);
    }
}

/// <summary>Bộ dựng chung cho test thông báo: DB in-memory, đồng hồ thủ công, secret thật, receiver giả.</summary>
public sealed class NotificationRig
{
    public static readonly string Key = Convert.ToBase64String(
        Enumerable.Range(1, 32).Select(i => (byte)(i + 40)).ToArray()
    );

    public string DbName { get; } = Guid.NewGuid().ToString();
    public ManualTimeProvider Time { get; } = new();
    public NotificationOptions Options { get; }
    public FakeHostResolver Resolver { get; } =
        new FakeHostResolver()
            .Set("hooks.example.com", "93.184.216.34")
            .Set("hooks.slack.com", "34.200.1.1");
    public RecordingHandler Handler { get; } = new();
    public INotificationSecretProtector Protector { get; }

    public NotificationRig(Action<NotificationOptions>? tweak = null)
    {
        Options = new NotificationOptions
        {
            SecretKey = Key,
            MaxAttempts = 4,
            BackoffBaseSeconds = 10,
            MaxBackoffSeconds = 3600,
            RequestTimeoutSeconds = 10,
        };
        tweak?.Invoke(Options);
        Protector = new AesGcmNotificationSecretProtector(Options);
    }

    public AppDbContext NewDb() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(DbName).Options);

    public OutboundUrlPolicy Policy => new(Options, Resolver);

    public HttpNotificationSender NewSender(
        INotificationSecretProtector? protector = null,
        OutboundUrlPolicy? policy = null
    ) =>
        new(
            new FakeHttpClientFactory(Handler),
            protector ?? Protector,
            policy ?? Policy,
            Options,
            Time
        );

    /// <param name="jitter">Mặc định 1.0 = không rút ngắn backoff nên mốc thử lại dễ đoán.</param>
    public NotificationProcessor NewProcessor(
        AppDbContext db,
        INotificationSender? sender = null,
        Func<double>? jitter = null
    ) => new(db, sender ?? NewSender(), Options, Time, null, jitter ?? (() => 1.0));

    public EfNotificationOutbox NewOutbox(AppDbContext db) => new(db, Options, Time);

    public async Task<(NotificationSubscription Subscription, string? Secret)> AddSubscriptionAsync(
        NotificationChannelKind kind = NotificationChannelKind.Webhook,
        string url = "https://hooks.example.com/in",
        IEnumerable<NotificationEventType>? events = null,
        Guid? projectId = null,
        Guid? tenantId = null
    )
    {
        string? secret = kind == NotificationChannelKind.Webhook ? "whsec_test_secret_value" : null;
        var uri = new Uri(url);
        var subscription = NotificationSubscription.Create(
            Guid.NewGuid(),
            tenantId ?? DefaultIds.TenantId,
            projectId,
            kind,
            "test",
            uri.IdnHost,
            Protector.Protect(uri.AbsoluteUri, NotificationSecretPurposes.Url),
            secret is null ? null : Protector.Protect(secret, NotificationSecretPurposes.Secret),
            events
                ?? new[]
                {
                    NotificationEventType.WorkRequestCompleted,
                    NotificationEventType.WorkRequestFailed,
                    NotificationEventType.WorkRequestCancelled,
                },
            "tester",
            Time.GetUtcNow().UtcDateTime
        );

        await using var db = NewDb();
        db.NotificationSubscriptions.Add(subscription);
        await db.SaveChangesAsync();
        return (subscription, secret);
    }

    public async Task<WorkRequest> AddRequestAsync(
        string title = "Add health endpoint",
        string description = "d",
        Guid? tenantId = null,
        Guid? projectId = null,
        bool running = false
    )
    {
        var w = new WorkRequest(
            Guid.NewGuid(),
            tenantId ?? DefaultIds.TenantId,
            projectId ?? DefaultIds.ProjectId,
            title,
            description,
            null,
            null,
            null
        );
        if (running)
            w.MarkRunning("worker-A", Time.GetUtcNow().UtcDateTime.AddSeconds(60));

        await using var db = NewDb();
        db.WorkRequests.Add(w);
        await db.SaveChangesAsync();
        return w;
    }

    /// <summary>Phát thông báo kết thúc cho request (như handler làm) và lưu, trả về các hàng đã tạo.</summary>
    public async Task<List<NotificationDelivery>> NotifyAsync(
        WorkRequest request,
        NotificationEventType type = NotificationEventType.WorkRequestCompleted
    )
    {
        await using (var db = NewDb())
        {
            await NewOutbox(db).EnqueueAsync(type, request, "corr-1", default);
            await db.SaveChangesAsync();
        }
        return await DeliveriesAsync();
    }

    public async Task<List<NotificationDelivery>> DeliveriesAsync()
    {
        await using var db = NewDb();
        return await db
            .NotificationDeliveries.AsNoTracking()
            .OrderBy(x => x.CreatedUtc)
            .ThenBy(x => x.Id)
            .ToListAsync();
    }

    public async Task<NotificationDelivery> DeliveryAsync(Guid id)
    {
        await using var db = NewDb();
        return await db.NotificationDeliveries.AsNoTracking().SingleAsync(x => x.Id == id);
    }
}
