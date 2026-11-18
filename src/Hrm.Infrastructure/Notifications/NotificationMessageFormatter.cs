using System.Text;
using System.Text.Json;
using Hrm.Contracts.Events;
using Hrm.Domain.Notifications;

namespace Hrm.Infrastructure.Notifications;

/// <summary>Dựng webhook snapshot hoặc Slack/Teams summary, không chứa code/log.</summary>
public static class NotificationMessageFormatter
{
    public static byte[] Build(
        NotificationChannelKind kind,
        NotificationEvent evt,
        string payloadJson
    )
    {
        if (!evt.HasValidShape())
            throw new ArgumentException("Invalid notification shape.", nameof(evt));
        return kind switch
        {
            NotificationChannelKind.Slack => JsonSerializer.SerializeToUtf8Bytes(BuildSlack(evt)),
            NotificationChannelKind.Teams => JsonSerializer.SerializeToUtf8Bytes(BuildTeams(evt)),
            _ => Encoding.UTF8.GetBytes(payloadJson),
        };
    }

    public static string Headline(string eventType) =>
        eventType switch
        {
            nameof(NotificationEventType.WorkRequestCompleted) => "Work request completed",
            nameof(NotificationEventType.WorkRequestFailed) => "Work request failed",
            nameof(NotificationEventType.WorkRequestCancelled) => "Work request cancelled",
            nameof(NotificationEventType.ApprovalRequired) => "Approval required",
            nameof(NotificationEventType.BudgetExceeded) => "Budget exceeded",
            nameof(NotificationEventType.BudgetThresholdCrossed) => "Budget threshold reached",
            _ => eventType,
        };

    public static object BuildSlack(NotificationEvent evt)
    {
        if (evt.Type == nameof(NotificationEventType.BudgetThresholdCrossed))
            return BuildCostSlack(evt);
        var work =
            evt.WorkRequest
            ?? throw new ArgumentException("Work request is required for legacy events.");
        var headline = Headline(evt.Type);
        var context = new List<object>
        {
            new { type = "mrkdwn", text = $"Status: *{SlackEscape(work.Status)}*" },
            new { type = "mrkdwn", text = $"Request: `{work.Id:D}`" },
        };
        AddSlackLink(context, work.Link, "Open request");
        return SlackMessage(
            $"{headline}: {work.Title}",
            $"*{headline}*\n{SlackEscape(work.Title)}",
            context
        );
    }

    private static object SlackMessage(string text, string section, List<object> context) =>
        new
        {
            text,
            blocks = new object[]
            {
                new { type = "section", text = new { type = "mrkdwn", text = section } },
                new { type = "context", elements = context },
            },
        };

    private static void AddSlackLink(List<object> context, string url, string title)
    {
        if (AbsoluteLink(url) is { } link)
            context.Add(new { type = "mrkdwn", text = $"<{link}|{title}>" });
    }

    public static object BuildTeams(NotificationEvent evt)
    {
        if (evt.Type == nameof(NotificationEventType.BudgetThresholdCrossed))
            return BuildCostTeams(evt);
        var work =
            evt.WorkRequest
            ?? throw new ArgumentException("Work request is required for legacy events.");
        var body = LegacyTeamsBody(evt, work);
        return TeamsEnvelope(TeamsCard(body, work.Link, "Open request"));
    }

    private static List<object> LegacyTeamsBody(
        NotificationEvent evt,
        NotificationWorkRequestRef work
    ) =>
        [
            new Dictionary<string, object?>
            {
                ["type"] = "TextBlock",
                ["text"] = Headline(evt.Type),
                ["weight"] = "Bolder",
                ["size"] = "Medium",
                ["wrap"] = true,
            },
            new Dictionary<string, object?>
            {
                ["type"] = "TextBlock",
                ["text"] = work.Title,
                ["wrap"] = true,
            },
            new Dictionary<string, object?>
            {
                ["type"] = "FactSet",
                ["facts"] = new[]
                {
                    Fact("Status", work.Status),
                    Fact("Request", work.Id.ToString("D")),
                    Fact("Event", evt.EventId.ToString("D")),
                },
            },
        ];

    private static Dictionary<string, object?> TeamsCard(
        object body,
        string url,
        string actionTitle
    )
    {
        var card = new Dictionary<string, object?>
        {
            ["$schema"] = "http://adaptivecards.io/schemas/adaptive-card.json",
            ["type"] = "AdaptiveCard",
            ["version"] = "1.4",
            ["body"] = body,
        };
        if (AbsoluteLink(url) is { } link)
            card["actions"] = new object[]
            {
                new
                {
                    type = "Action.OpenUrl",
                    title = actionTitle,
                    url = link,
                },
            };
        return card;
    }

    private static object TeamsEnvelope(Dictionary<string, object?> card) =>
        new
        {
            type = "message",
            attachments = new object[]
            {
                new
                {
                    contentType = "application/vnd.microsoft.card.adaptive",
                    contentUrl = (string?)null,
                    content = card,
                },
            },
        };

    private static object BuildCostSlack(NotificationEvent evt)
    {
        var cost = RequireCostShape(evt);
        var text = FormattableString.Invariant(
            $"Budget threshold {cost.ThresholdPercent}% reached: {cost.Scope}, known spent {cost.SpentUsd:0.######} + active reserved {cost.ActiveReservedUsd:0.######} USD, cap {cost.LimitUsd:0.######} USD."
        );
        var context = new List<object>
        {
            new { type = "mrkdwn", text = $"Project: `{evt.ProjectId:D}`" },
            new { type = "mrkdwn", text = $"Alert: `{cost.Id:D}`" },
        };
        AddSlackLink(context, cost.Link, "Open cost report");
        return SlackMessage(text, $"*Budget threshold reached*\n{SlackEscape(text)}", context);
    }

    private static object BuildCostTeams(NotificationEvent evt)
    {
        var cost = RequireCostShape(evt);
        var body = new object[]
        {
            new
            {
                type = "TextBlock",
                text = "Budget threshold reached",
                weight = "Bolder",
                wrap = true,
            },
            new { type = "FactSet", facts = CostFacts(evt.ProjectId, cost) },
        };
        return TeamsEnvelope(TeamsCard(body, cost.Link, "Open cost report"));
    }

    private static NotificationCostAlertRef RequireCostShape(NotificationEvent evt)
    {
        if (!evt.HasValidShape())
            throw new ArgumentException("Invalid cost notification shape.");
        return evt.CostAlert!;
    }

    private static object[] CostFacts(Guid projectId, NotificationCostAlertRef cost) =>
        [
            Fact("Project", projectId.ToString("D")),
            Fact("Alert", cost.Id.ToString("D")),
            Fact("Scope", cost.Scope),
            Fact("Threshold", FormattableString.Invariant($"{cost.ThresholdPercent}%")),
            Fact(
                "Known spent + active reserved USD",
                FormattableString.Invariant(
                    $"{cost.SpentUsd:0.######} + {cost.ActiveReservedUsd:0.######}"
                )
            ),
            Fact("Cap USD", FormattableString.Invariant($"{cost.LimitUsd:0.######}")),
        ];

    private static object Fact(string title, string value) => new { title, value };

    private static string? AbsoluteLink(string link) =>
        Uri.TryCreate(link, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
        && !link.Contains('|')
        && !link.Contains('>')
        && !link.Contains('<')
            ? uri.AbsoluteUri
            : null;

    private static string SlackEscape(string text) =>
        text.Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal);
}
