using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace RunsReader;

// GET /api/runs/{id}/pty (WebSocket) and DELETE /api/runs/{id}/pty. The reader's request middleware has already checked Host, Origin (when present) and auth;
// this class additionally requires an Origin header and a known run before any shell is started.
public sealed class PtyEndpoint(RequestSecurity security, RunsStore store, PtyRegistry registry)
{
    private const int MaxMessageBytes = 1024 * 1024;
    private const short DefaultCols = 120,
        DefaultRows = 30;

    public void Map(WebApplication app)
    {
        app.MapGet("/api/runs/{id}/pty", ConnectAsync);
        app.MapDelete("/api/runs/{id}/pty", EndAsync);
    }

    private bool OriginAllowed(HttpContext context) =>
        !string.IsNullOrEmpty(context.Request.Headers.Origin) && security.CheckOrigin(context);

    private async Task EndAsync(HttpContext context, string id)
    {
        if (!OriginAllowed(context))
        {
            await Reply(context, 403, "Origin required.");
            return;
        }
        if (store.GetRun(id) is null)
        {
            await Reply(context, 404, "Run not found.");
            return;
        }
        var ended = registry.End(id);
        await context.Response.WriteAsJsonAsync(new { ok = true, ended });
    }

    private async Task ConnectAsync(HttpContext context, string id)
    {
        if (!OriginAllowed(context))
        {
            await Reply(context, 403, "Origin required.");
            return;
        }
        if (store.GetRun(id) is null)
        {
            await Reply(context, 404, "Run not found.");
            return;
        }
        if (!context.WebSockets.IsWebSocketRequest)
        {
            await Reply(context, 400, "WebSocket upgrade required.");
            return;
        }

        var cols = IntQuery(context, "cols") ?? DefaultCols;
        var rows = IntQuery(context, "rows") ?? DefaultRows;
        PtySession session;
        bool created;
        try
        {
            session = registry.GetOrCreate(
                id,
                PtySession.ClampCols(cols),
                PtySession.ClampRows(rows),
                out created
            );
        }
        catch (Exception exception)
            when (exception
                    is IOException
                        or System.ComponentModel.Win32Exception
                        or InvalidOperationException
            )
        {
            await Reply(context, 500, "Could not start the shell: " + exception.Message);
            return;
        }

        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        var attachment = session.Attach();
        if (!created)
            session.Resize(cols, rows);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            context.RequestAborted
        );
        var send = SendLoopAsync(socket, attachment, cancellation.Token);
        var receive = ReceiveLoopAsync(socket, session, attachment, cancellation.Token);
        try
        {
            await Task.WhenAny(send, receive);
        }
        finally
        {
            session.Detach(attachment);
            await CloseAsync(socket, attachment, session);
            await cancellation.CancelAsync();
            try
            {
                await Task.WhenAll(send, receive);
            }
            catch (Exception)
            { /* cancelled or socket aborted */
            }
        }
    }

    private static async Task SendLoopAsync(
        WebSocket socket,
        PtyAttachment attachment,
        CancellationToken token
    )
    {
        var decoder = new UTF8Encoding(false).GetDecoder();
        try
        {
            await foreach (var chunk in attachment.Output.Reader.ReadAllAsync(token))
            {
                // The decoder keeps a split multi-byte character across chunks.
                var chars = new char[chunk.Length + 4];
                var count = decoder.GetChars(chunk, 0, chunk.Length, chars, 0, flush: false);
                if (count == 0 || socket.State != WebSocketState.Open)
                    continue;
                await socket.SendAsync(
                    Encoding.UTF8.GetBytes(chars, 0, count),
                    WebSocketMessageType.Text,
                    true,
                    token
                );
            }
        }
        catch (Exception exception)
            when (exception
                    is OperationCanceledException
                        or WebSocketException
                        or ObjectDisposedException
            ) { }
    }

    private async Task ReceiveLoopAsync(
        WebSocket socket,
        PtySession session,
        PtyAttachment attachment,
        CancellationToken token
    )
    {
        var buffer = new byte[8192];
        using var message = new MemoryStream();
        var oversized = false;
        try
        {
            while (socket.State == WebSocketState.Open && !token.IsCancellationRequested)
            {
                var result = await socket.ReceiveAsync(buffer, token);
                if (result.MessageType == WebSocketMessageType.Close)
                    return;
                if (message.Length + result.Count > MaxMessageBytes)
                    oversized = true;
                else if (!oversized)
                    message.Write(buffer, 0, result.Count);
                if (!result.EndOfMessage)
                    continue;
                if (!oversized && result.MessageType == WebSocketMessageType.Text)
                    HandleMessage(message.ToArray(), session, attachment);
                message.SetLength(0);
                oversized = false;
            }
        }
        catch (Exception exception)
            when (exception
                    is OperationCanceledException
                        or WebSocketException
                        or ObjectDisposedException
            ) { }
    }

    // Client messages are JSON: {"type":"input","data":"..."} or {"type":"resize","cols":N,"rows":M}. Anything else is ignored.
    private static void HandleMessage(byte[] payload, PtySession session, PtyAttachment attachment)
    {
        if (!session.IsCurrent(attachment))
            return;
        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (
                root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("type", out var type)
                || type.ValueKind != JsonValueKind.String
            )
                return;
            switch (type.GetString())
            {
                case "input"
                    when root.TryGetProperty("data", out var data)
                        && data.ValueKind == JsonValueKind.String:
                    session.WriteInput(data.GetString() ?? "");
                    break;
                case "resize"
                    when root.TryGetProperty("cols", out var cols)
                        && root.TryGetProperty("rows", out var rows)
                        && cols.TryGetInt32(out var c)
                        && rows.TryGetInt32(out var r):
                    session.Resize(c, r);
                    break;
            }
        }
        catch (JsonException) { }
    }

    private static async Task CloseAsync(
        WebSocket socket,
        PtyAttachment attachment,
        PtySession session
    )
    {
        if (socket.State is not (WebSocketState.Open or WebSocketState.CloseReceived))
            return;
        var status = attachment.Replaced
            ? WebSocketCloseStatus.PolicyViolation
            : WebSocketCloseStatus.NormalClosure;
        var reason =
            attachment.Replaced ? "Replaced by a newer connection."
            : session.HasExited ? "Shell exited."
            : "Closed.";
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await socket.CloseOutputAsync(status, reason, timeout.Token);
        }
        catch (Exception exception)
            when (exception
                    is OperationCanceledException
                        or WebSocketException
                        or ObjectDisposedException
            ) { }
    }

    private static int? IntQuery(HttpContext context, string name) =>
        int.TryParse(context.Request.Query[name].ToString(), out var value) ? value : null;

    private static async Task Reply(HttpContext context, int status, string error)
    {
        context.Response.StatusCode = status;
        await context.Response.WriteAsJsonAsync(new { ok = false, error });
    }
}
