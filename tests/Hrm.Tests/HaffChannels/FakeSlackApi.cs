using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Hrm.Infrastructure.Chat.Slack;

namespace Hrm.Tests.HaffChannels;

/// <summary>In-memory stand-in for the Slack Web API. Test-only: never talks to a real workspace.</summary>
public sealed class FakeSlackApi : HttpMessageHandler
{
    private int _next = 1;

    public string Team { get; set; } = "T0TEAM";
    public string Bot { get; set; } = "U0BOT";
    public List<string> Members { get; } = ["U0USER", "U0BOT"];
    public List<FakeSlackMessage> Messages { get; } = [];
    public List<string> PostBodies { get; } = [];
    public List<string> Authorization { get; } = [];
    public int PostCalls { get; private set; }
    public int? RejectPost { get; set; }
    public string? RejectPostError { get; set; }
    public TimeSpan? RetryAfter { get; set; }

    /// <summary>The message is stored (Slack accepted it) but the response never reaches the caller.</summary>
    public bool LoseResponseAfterPost { get; set; }

    public Func<DateTime> Now { get; set; } = () => DateTime.UtcNow;

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken ct
    )
    {
        var method = request.RequestUri!.AbsolutePath.Split('/').Last();
        Authorization.Add(request.Headers.Authorization?.ToString() ?? "");
        var body = request.Content is null
            ? ""
            : request.Content.ReadAsStringAsync(ct).GetAwaiter().GetResult();
        return Task.FromResult(
            Handle(method, body, request.Content?.Headers.ContentType?.MediaType)
        );
    }

    private HttpResponseMessage Handle(string method, string body, string? contentType)
    {
        switch (method)
        {
            case "auth.test":
                return Json(
                    new
                    {
                        ok = true,
                        team_id = Team,
                        user_id = Bot,
                    }
                );
            case "conversations.members":
                return Json(
                    new
                    {
                        ok = true,
                        members = Members,
                        response_metadata = new { next_cursor = "" },
                    }
                );
            case "conversations.replies":
            {
                var form = Form(body);
                var ts = form.GetValueOrDefault("ts") ?? "";
                var rows = Messages
                    .Where(m =>
                        m.Channel == form.GetValueOrDefault("channel")
                        && (m.Ts == ts || m.Thread == ts)
                    )
                    .Select(m =>
                        m.IsBot
                            ? (object)
                                new
                                {
                                    ts = m.Ts,
                                    user = m.User,
                                    bot_id = "B0BOT",
                                    text = m.Text,
                                    thread_ts = m.Thread,
                                }
                            : new
                            {
                                ts = m.Ts,
                                user = m.User,
                                bot_id = (string?)null,
                                text = m.Text,
                                thread_ts = m.Thread,
                            }
                    );
                return Json(
                    new
                    {
                        ok = true,
                        messages = rows,
                        response_metadata = new { next_cursor = "" },
                    }
                );
            }
            case "chat.postMessage":
            {
                PostCalls++;
                PostBodies.Add(body);
                if (RejectPost is { } status)
                {
                    var rejected = new HttpResponseMessage((HttpStatusCode)status)
                    {
                        Content = new StringContent("{}", Encoding.UTF8, "application/json"),
                    };
                    if (RetryAfter is { } wait)
                        rejected.Headers.RetryAfter = new(wait);
                    return rejected;
                }
                if (RejectPostError is { } error)
                    return Json(new { ok = false, error });
                using var doc = JsonDocument.Parse(body);
                var ts = SlackEventMapper.FormatTs(Now().AddMilliseconds(_next++));
                Messages.Add(
                    new FakeSlackMessage(
                        doc.RootElement.GetProperty("channel").GetString()!,
                        ts,
                        doc.RootElement.GetProperty("thread_ts").GetString()!,
                        Bot,
                        doc.RootElement.GetProperty("text").GetString()!,
                        true
                    )
                );
                if (LoseResponseAfterPost)
                    throw new HttpRequestException(
                        "connection reset after the server accepted the message"
                    );
                return Json(
                    new
                    {
                        ok = true,
                        channel = "C0ROOM",
                        ts,
                    }
                );
            }
            default:
                return Json(new { ok = false, error = "unknown_method" });
        }
    }

    private static Dictionary<string, string> Form(string body) =>
        body.Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2))
            .ToDictionary(
                p => Uri.UnescapeDataString(p[0]),
                p => Uri.UnescapeDataString(p.Length > 1 ? p[1].Replace('+', ' ') : "")
            );

    private static HttpResponseMessage Json(object value) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(value),
                Encoding.UTF8,
                "application/json"
            ),
        };

    public static string Ts(DateTime utc) => SlackEventMapper.FormatTs(utc);

    public static string Culture(double value) => value.ToString(CultureInfo.InvariantCulture);
}

public sealed record FakeSlackMessage(
    string Channel,
    string Ts,
    string Thread,
    string User,
    string Text,
    bool IsBot = false
);
