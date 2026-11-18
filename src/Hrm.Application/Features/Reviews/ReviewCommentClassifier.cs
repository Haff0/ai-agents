using System.Text.Json;
using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Reviews;
using Hrm.Application.Abstractions.Security;
using Hrm.Domain.Tasks;

namespace Hrm.Application.Features.Reviews;

/// <summary>Rules first; unknown model output never grants permission or changes execution policy.</summary>
public sealed class ReviewCommentClassifier(
    IOutputRedactor redactor,
    IReviewCommentModel? model = null
) : IReviewCommentClassifier
{
    public async Task<ClassifiedReviewFeedback> ClassifyAsync(
        ReviewFeedback feedback,
        WorkRequest request,
        CancellationToken ct
    )
    {
        var known = ApplyRules(feedback);
        if (known is not null)
            return known;
        if (model is null)
            return new(
                feedback,
                ReviewFeedbackKind.NoAction,
                "No unambiguous requested change was identified; please clarify."
            );
        try
        {
            var response = await model.ClassifyAsync(feedback, request, ct);
            using var document = JsonDocument.Parse(
                response,
                new JsonDocumentOptions { MaxDepth = 4 }
            );
            var root = document.RootElement;
            var kind = root.GetProperty("kind").GetString() switch
            {
                "action" => ReviewFeedbackKind.Action,
                "question" => ReviewFeedbackKind.Question,
                "ack" => ReviewFeedbackKind.Acknowledgement,
                _ => ReviewFeedbackKind.NoAction,
            };
            var answer =
                root.TryGetProperty("answer", out var value)
                && value.ValueKind == JsonValueKind.String
                    ? redactor.Redact(value.GetString() ?? "")
                    : "Please clarify the requested change.";
            return new(feedback, kind, answer[..Math.Min(answer.Length, 1000)]);
        }
        catch (Exception ex)
            when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return new(
                feedback,
                ReviewFeedbackKind.NoAction,
                "Feedback classification was unavailable; a maintainer should review this item."
            );
        }
    }

    public static ClassifiedReviewFeedback? ApplyRules(ReviewFeedback feedback)
    {
        var text = feedback.Body.Trim();
        if (feedback.Kind == "check")
        {
            var infrastructure =
                feedback.Conclusion is not "failure"
                || Regex.IsMatch(
                    text,
                    @"runner (offline|unavailable)|infrastructure|network (error|timeout)|rate.?limit|out of (disk|memory)|permission denied|service unavailable",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                    TimeSpan.FromMilliseconds(100)
                );
            return new(
                feedback,
                infrastructure ? ReviewFeedbackKind.Infrastructure : ReviewFeedbackKind.CiFailure
            );
        }
        if (
            Regex.IsMatch(
                text,
                @"^(lgtm|looks good( to me)?|thanks|thank you|ack|approved)[.!\s]*$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                TimeSpan.FromMilliseconds(100)
            )
        )
            return new(feedback, ReviewFeedbackKind.Acknowledgement);
        if (
            Regex.IsMatch(
                text,
                @"\b(please|must|should|needs? to|request|rename|replace|remove|fix|add|change|avoid|use instead|bug|incorrect)\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                TimeSpan.FromMilliseconds(100)
            )
        )
            return new(feedback, ReviewFeedbackKind.Action);
        if (text.EndsWith('?'))
            return new(
                feedback,
                ReviewFeedbackKind.Question,
                "Please clarify the desired behavior if the proposed diff does not answer this question. A maintainer makes the final review decision."
            );
        return null;
    }
}
