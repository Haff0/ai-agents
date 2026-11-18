using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Hrm.Application.Abstractions.Chat;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Infrastructure.Chat.Slack;
using Microsoft.Extensions.Options;

namespace Hrm.Worker;

/// <summary>
/// Holds one Slack Socket Mode connection per connection configured with <c>Transport: Socket</c>, so no public URL
/// is needed. Each envelope is acknowledged first, then normalised and handed to the same inbox as every other path.
/// Several Workers may each hold a socket: the (binding, message) receipt removes duplicates.
/// </summary>
public sealed class SlackSocketHostedService(
    IServiceScopeFactory scopes,
    IHttpClientFactory http,
    IOptions<RocketChatOptions> common,
    IOptions<SlackChatOptions> slack,
    ILogger<SlackSocketHostedService> logger
) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!common.Value.Enabled || !slack.Value.Enabled)
            return;
        var sockets = slack
            .Value.Connections.Where(c =>
                string.Equals(
                    c.Transport,
                    nameof(ChatTransport.Socket),
                    StringComparison.OrdinalIgnoreCase
                )
            )
            .Select(c => RunConnectionAsync(c, stoppingToken))
            .ToArray();
        await Task.WhenAll(sockets);
    }

    private async Task RunConnectionAsync(SlackConnection connection, CancellationToken ct)
    {
        var delay = TimeSpan.FromSeconds(5);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await ListenAsync(connection, ct);
                delay = TimeSpan.FromSeconds(5);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception)
            {
                // Never log envelope bodies, tokens or exception text from the platform.
                logger.LogWarning(
                    "Slack socket '{Connection}' unavailable; reconnecting.",
                    connection.Id
                );
                delay = TimeSpan.FromSeconds(Math.Min(60, delay.TotalSeconds * 2));
            }
            try
            {
                await Task.Delay(delay, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task ListenAsync(SlackConnection c, CancellationToken ct)
    {
        var appToken = Environment.GetEnvironmentVariable(c.AppTokenEnv);
        if (string.IsNullOrEmpty(appToken))
            throw new InvalidOperationException("slack.app_token_missing");
        var url = await OpenAsync(c, appToken, ct);
        using var socket = new ClientWebSocket();
        await socket.ConnectAsync(url, ct);
        var buffer = new byte[64 * 1024];
        while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            using var frame = new MemoryStream();
            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(buffer, ct);
                if (result.MessageType == WebSocketMessageType.Close)
                    return;
                if (frame.Length + result.Count > 1_000_000)
                    throw new InvalidOperationException("slack.frame_too_large");
                frame.Write(buffer, 0, result.Count);
            } while (!result.EndOfMessage);
            using var doc = JsonDocument.Parse(frame.ToArray());
            var root = doc.RootElement;
            if (Str(root, "envelope_id") is { Length: > 0 } envelope)
                await socket.SendAsync(
                    Encoding.UTF8.GetBytes(
                        JsonSerializer.Serialize(new { envelope_id = envelope })
                    ),
                    WebSocketMessageType.Text,
                    true,
                    ct
                );
            switch (Str(root, "type"))
            {
                case "disconnect":
                    return; // refresh_requested or link_disabled: reconnect to a fresh URL
                case "events_api" when root.TryGetProperty("payload", out var payload):
                    await IngestAsync(c, payload, ct);
                    break;
            }
        }
    }

    private async Task IngestAsync(SlackConnection c, JsonElement payload, CancellationToken ct)
    {
        if (Str(payload, "team_id") != c.TeamId)
            return;
        using var scope = scopes.CreateScope();
        var channel = scope
            .ServiceProvider.GetServices<IChatChannel>()
            .FirstOrDefault(x => x.Kind == ChatChannelKind.Slack);
        var info = channel?.Connections.SingleOrDefault(x => x.Id == c.Id);
        if (info is null)
            return;
        var messages = SlackEventMapper.FromCallback(info, payload);
        if (messages.Count == 0)
            return;
        await scope
            .ServiceProvider.GetRequiredService<IChatInboundGateway>()
            .IngestAsync(ChatChannelKind.Slack, c.Id, messages, ct);
    }

    private async Task<Uri> OpenAsync(SlackConnection c, string appToken, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            new Uri(new Uri(c.ApiBaseUrl), "apps.connections.open")
        );
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
            "Bearer",
            appToken
        );
        using var response = await http.CreateClient(SlackChannelAdapter.ClientName)
            .SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var ok =
            doc.RootElement.TryGetProperty("ok", out var flag)
            && flag.ValueKind == JsonValueKind.True;
        if (
            !ok
            || !Uri.TryCreate(Str(doc.RootElement, "url"), UriKind.Absolute, out var url)
            || url.Scheme != "wss"
        )
            throw new InvalidOperationException("slack.socket_open_failed");
        return url;
    }

    private static string Str(JsonElement node, string key) =>
        node.ValueKind == JsonValueKind.Object
        && node.TryGetProperty(key, out var p)
        && p.ValueKind == JsonValueKind.String
            ? p.GetString()!
            : "";
}
