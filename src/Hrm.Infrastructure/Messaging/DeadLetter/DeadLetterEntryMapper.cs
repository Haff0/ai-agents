using System.Globalization;
using System.Text;
using Hrm.Application.Abstractions.Messaging;
using Hrm.Application.Features.WorkRequests.Lifecycle;

namespace Hrm.Infrastructure.Messaging.DeadLetter;

/// <summary>Dựng <see cref="DeadLetterEntry"/> từ thuộc tính/header của message trong DLQ (hàm thuần, test được không cần broker).</summary>
public static class DeadLetterEntryMapper
{
    private const int PreviewChars = 500;

    public static DeadLetterEntry From(
        string? messageId,
        string? correlationId,
        string? type,
        IDictionary<string, object?>? headers,
        string body
    )
    {
        Guid? workRequestId = DeadLetterAdminHandler.TryReadWorkRequestId(body, out var id)
            ? id
            : null;
        DateTime? deadUtc = DateTime.TryParse(
            HeaderString(headers, RabbitTopology.DeadUtcHeader),
            CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
            out var parsed
        )
            ? parsed
            : null;

        return new DeadLetterEntry(
            string.IsNullOrWhiteSpace(messageId) ? "unknown" : messageId,
            workRequestId,
            type,
            HeaderString(headers, RabbitTopology.DeadReasonHeader),
            HeaderString(headers, RabbitTopology.DeadKindHeader),
            HeaderInt(headers, RabbitTopology.AttemptHeader),
            deadUtc,
            HeaderString(headers, RabbitTopology.OriginalRoutingKeyHeader),
            correlationId,
            body.Length <= PreviewChars ? body : body[..PreviewChars],
            DeadLetterAdminHandler.TryReadGuid(body, "TenantId", out var tenantId) ? tenantId : null
        );
    }

    /// <summary>Header kiểu chuỗi từ RabbitMQ thường về dạng byte[] (UTF-8).</summary>
    public static string? HeaderString(IDictionary<string, object?>? headers, string key)
    {
        if (headers is null || !headers.TryGetValue(key, out var raw) || raw is null)
            return null;
        return raw switch
        {
            byte[] bytes => Encoding.UTF8.GetString(bytes),
            ReadOnlyMemory<byte> memory => Encoding.UTF8.GetString(memory.Span),
            string text => text,
            _ => Convert.ToString(raw, CultureInfo.InvariantCulture),
        };
    }

    public static int HeaderInt(IDictionary<string, object?>? headers, string key) =>
        int.TryParse(
            HeaderString(headers, key),
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out var value
        )
            ? value
            : 0;
}
