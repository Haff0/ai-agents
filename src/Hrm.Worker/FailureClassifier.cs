using System.Text.Json;
using Hrm.Application.Features.WorkRequests.Execution;

namespace Hrm.Worker;

public enum FailureKind
{
    /// <summary>Có thể khỏi khi thử lại (DB/mạng/broker tạm lỗi, timeout...).</summary>
    Transient,

    /// <summary>Thử lại vô ích (message hỏng, dữ liệu sai, vi phạm quy tắc nghiệp vụ): thẳng vào DLQ.</summary>
    Permanent,
}

/// <summary>Cố ý bảo thủ: chỉ coi là vĩnh viễn những lỗi chắc chắn lặp lại; còn lại là tạm thời (bị chặn bởi số lần thử).</summary>
public static class FailureClassifier
{
    public static FailureKind Classify(Exception exception) =>
        exception switch
        {
            PermanentFailureException => FailureKind.Permanent,
            WorkRequestExecutionException => FailureKind.Permanent,
            JsonException or FormatException or ArgumentException or NotSupportedException =>
                FailureKind.Permanent,
            // Chuyển trạng thái trái quy tắc của Domain: lần sau vẫn sai.
            InvalidOperationException ex
                when ex.Message.StartsWith("Cannot transition", StringComparison.Ordinal) =>
                FailureKind.Permanent,
            AggregateException { InnerException: { } inner } => Classify(inner),
            _ => FailureKind.Transient,
        };
}

/// <summary>Đánh dấu rõ một lỗi là vĩnh viễn để đi thẳng vào DLQ.</summary>
public sealed class PermanentFailureException : Exception
{
    public PermanentFailureException(string message, Exception? inner = null)
        : base(message, inner) { }
}
