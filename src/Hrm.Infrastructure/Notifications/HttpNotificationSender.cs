using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Hrm.Application.Abstractions.Notifications;
using Hrm.Contracts.Events;
using Hrm.Contracts.Notifications;
using Hrm.Domain.Notifications;
using Microsoft.Extensions.Logging;

namespace Hrm.Infrastructure.Notifications;

public enum SendOutcome
{
    Delivered,

    /// <summary>Lỗi có thể tự hết (mạng, 5xx, 429...): thử lại theo backoff.</summary>
    Retry,

    /// <summary>Lỗi chắc chắn lặp lại (URL bị chặn, 4xx, cấu hình sai): vào dead-letter ngay.</summary>
    Permanent,
}

public sealed record SendResult(
    SendOutcome Outcome,
    int? StatusCode = null,
    string? Error = null,
    TimeSpan? RetryAfter = null
)
{
    public static SendResult Delivered(int status) => new(SendOutcome.Delivered, status);

    public static SendResult Retry(string error, int? status = null, TimeSpan? retryAfter = null) =>
        new(SendOutcome.Retry, status, error, retryAfter);

    public static SendResult Permanent(string error, int? status = null) =>
        new(SendOutcome.Permanent, status, error);
}

/// <summary>Gửi một <see cref="NotificationDelivery"/> tới subscription của nó. Không bao giờ ném lỗi của bên nhận ra ngoài.</summary>
public interface INotificationSender
{
    Task<SendResult> SendAsync(
        NotificationDelivery delivery,
        NotificationSubscription subscription,
        CancellationToken ct
    );
}

/// <summary>
/// Gửi qua HTTP bằng <see cref="IHttpClientFactory"/> (client có chốt chặn SSRF khi kết nối, không theo redirect).
/// Webhook được ký HMAC-SHA256 kèm timestamp; Slack/Teams nhận tin nhắn dựng sẵn. Không bao giờ ghi URL đầy đủ vào log
/// hay lỗi (URL Slack/Teams chứa token): chỉ host.
/// </summary>
public sealed class HttpNotificationSender : INotificationSender
{
    public const string HttpClientName = "hrm-notifications";
    public const string UserAgent = "Hrm-Notifications/1.0";

    private readonly IHttpClientFactory _clients;
    private readonly INotificationSecretProtector _protector;
    private readonly OutboundUrlPolicy _policy;
    private readonly NotificationOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<HttpNotificationSender>? _logger;

    public HttpNotificationSender(
        IHttpClientFactory clients,
        INotificationSecretProtector protector,
        OutboundUrlPolicy policy,
        NotificationOptions options,
        TimeProvider? time = null,
        ILogger<HttpNotificationSender>? logger = null
    )
    {
        _clients = clients;
        _protector = protector;
        _policy = policy;
        _options = options;
        _time = time ?? TimeProvider.System;
        _logger = logger;
    }

    private static bool MatchesCostDelivery(
        NotificationEvent evt,
        NotificationDelivery delivery,
        NotificationSubscription subscription
    )
    {
        if (
            delivery.EventType != nameof(NotificationEventType.BudgetThresholdCrossed)
            && evt.Type != nameof(NotificationEventType.BudgetThresholdCrossed)
        )
            return true;
        return delivery.EventType == evt.Type
            && delivery.EventId == evt.EventId
            && delivery.TenantId == evt.TenantId
            && delivery.WorkRequestId is null
            && delivery.SubscriptionId == subscription.Id
            && subscription.TenantId == evt.TenantId
            && (subscription.ProjectId is null || subscription.ProjectId == evt.ProjectId)
            && CostAlertNotificationAuthorization.HasExplicitOptIn(subscription);
    }

    public async Task<SendResult> SendAsync(
        NotificationDelivery delivery,
        NotificationSubscription subscription,
        CancellationToken ct
    )
    {
        var evt = ParseEvent(delivery.Payload);
        if (evt is null || !evt.HasValidShape())
            return SendResult.Permanent("Stored payload is not a valid notification event.");
        if (!MatchesCostDelivery(evt, delivery, subscription))
            return SendResult.Permanent("Stored cost notification does not match its delivery.");

        var (url, secret, failure) = Unprotect(subscription);
        if (failure is not null)
            return failure;

        // Chính sách có thể đã siết lại (allowlist) sau khi đăng ký: kiểm tra lại trước mỗi lần gửi.
        var (uri, policyError) = _policy.Check(url!);
        if (uri is null)
            return SendResult.Permanent($"Destination no longer allowed: {policyError}");

        var body = NotificationMessageFormatter.Build(subscription.Kind, evt, delivery.Payload);
        if (body.Length > _options.EffectiveMaxPayloadBytes)
            return SendResult.Permanent(
                $"Payload is {body.Length} bytes, over the {_options.EffectiveMaxPayloadBytes} byte limit."
            );

        using var request = BuildRequest(uri, delivery, body, secret);
        return await PostAsync(request, ct);
    }

    private static NotificationEvent? ParseEvent(string payload)
    {
        try
        {
            return NotificationEvent.FromJson(payload);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <summary>Giải mã URL (và secret của webhook); lỗi cấu hình thì thử lại, lỗi giải mã thì dead-letter.</summary>
    private (string? Url, string? Secret, SendResult? Failure) Unprotect(
        NotificationSubscription subscription
    )
    {
        try
        {
            var url = _protector.Unprotect(
                subscription.UrlProtected,
                NotificationSecretPurposes.Url
            );
            if (subscription.Kind != NotificationChannelKind.Webhook)
                return (url, null, null);
            if (subscription.SecretProtected is null)
                return (null, null, SendResult.Permanent("Webhook subscription has no secret."));
            var secret = _protector.Unprotect(
                subscription.SecretProtected,
                NotificationSecretPurposes.Secret
            );
            return (url, secret, null);
        }
        catch (NotificationsNotConfiguredException ex)
        {
            // Cấu hình thiếu là việc của vận hành, có thể sửa sau: thử lại (có backoff) thay vì mất thông báo.
            return (null, null, SendResult.Retry(ex.Message));
        }
        catch (CryptographicException)
        {
            return (
                null,
                null,
                SendResult.Permanent(
                    "Stored destination cannot be decrypted (was Notifications:SecretKey changed?). Recreate the subscription."
                )
            );
        }
    }

    private HttpRequestMessage BuildRequest(
        Uri uri,
        NotificationDelivery delivery,
        byte[] body,
        string? secret
    )
    {
        var request = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new ByteArrayContent(body),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json")
        {
            CharSet = "utf-8",
        };
        request.Headers.UserAgent.ParseAdd(UserAgent);
        request.Headers.TryAddWithoutValidation(
            WebhookSignature.EventIdHeader,
            delivery.EventId.ToString("D")
        );
        request.Headers.TryAddWithoutValidation(
            WebhookSignature.EventTypeHeader,
            delivery.EventType
        );
        request.Headers.TryAddWithoutValidation(
            WebhookSignature.DeliveryIdHeader,
            delivery.Id.ToString("D")
        );
        if (secret is not null)
        {
            // Ký lại ở mỗi lần thử với timestamp mới (body giữ nguyên) để bên nhận kiểm tra độ tươi.
            var timestamp = _time.GetUtcNow().ToUnixTimeSeconds();
            request.Headers.TryAddWithoutValidation(
                WebhookSignature.TimestampHeader,
                timestamp.ToString(System.Globalization.CultureInfo.InvariantCulture)
            );
            request.Headers.TryAddWithoutValidation(
                WebhookSignature.SignatureHeader,
                WebhookSignature.Compute(secret, timestamp, body)
            );
        }
        return request;
    }

    private async Task<SendResult> PostAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_options.RequestTimeout);
        try
        {
            var client = _clients.CreateClient(HttpClientName);
            using var response = await client.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token
            );
            return Classify(response);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw; // đang tắt: dispatcher nhả claim
        }
        catch (OperationCanceledException)
        {
            return SendResult.Retry($"Timed out after {_options.RequestTimeout.TotalSeconds:0}s.");
        }
        catch (OutboundBlockedException ex)
        {
            return SendResult.Permanent(ex.Message);
        }
        catch (HttpRequestException ex) when (FindBlocked(ex) is { } blocked)
        {
            return SendResult.Permanent(blocked.Message);
        }
        catch (HttpRequestException ex)
        {
            _logger?.LogWarning(
                "Gửi thông báo tới {Host} lỗi mạng: {Error}",
                request.RequestUri!.Host,
                ex.Message
            );
            return SendResult.Retry(Truncate($"Network error: {ex.Message}", 500));
        }
    }

    private SendResult Classify(HttpResponseMessage response)
    {
        var status = (int)response.StatusCode;
        if (status is >= 200 and < 300)
            return SendResult.Delivered(status);

        if (status is >= 300 and < 400)
            return SendResult.Permanent(
                $"Receiver answered {status}; redirects are not followed.",
                status
            );

        // 408/425/429 và 5xx là tạm thời; các 4xx còn lại (400/401/403/404/410...) lặp lại y nguyên nên không thử lại.
        if (status is 408 or 425 or 429 or >= 500)
            return SendResult.Retry($"Receiver answered {status}.", status, RetryAfterOf(response));

        return SendResult.Permanent($"Receiver rejected the notification with {status}.", status);
    }

    private TimeSpan? RetryAfterOf(HttpResponseMessage response)
    {
        var header = response.Headers.RetryAfter;
        if (header is null)
            return null;
        var wait =
            header.Delta ?? (header.Date is { } date ? date - _time.GetUtcNow() : (TimeSpan?)null);
        if (wait is null || wait <= TimeSpan.Zero)
            return null;
        var cap = TimeSpan.FromSeconds(Math.Max(1, _options.MaxBackoffSeconds));
        return wait > cap ? cap : wait;
    }

    private static OutboundBlockedException? FindBlocked(Exception ex)
    {
        for (var e = ex.InnerException; e is not null; e = e.InnerException)
            if (e is OutboundBlockedException blocked)
                return blocked;
        return null;
    }

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max];
}
