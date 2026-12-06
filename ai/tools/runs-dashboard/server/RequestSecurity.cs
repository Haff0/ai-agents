using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace RunsReader;

public sealed class RequestSecurity(ReaderOptions options)
{
    private readonly ConcurrentDictionary<string, byte> sessions = new(StringComparer.Ordinal);

    public bool CheckHost(HttpContext context) => MatchesHost(context.Request.Host.Host, context.Request.Host.Port);

    public bool CheckOrigin(HttpContext context)
    {
        var origin = context.Request.Headers.Origin.ToString();
        return string.IsNullOrEmpty(origin) || origin == $"http://127.0.0.1:{options.Port}" || origin == $"http://localhost:{options.Port}";
    }

    public bool HasBearer(HttpContext context)
    {
        var auth = context.Request.Headers.Authorization.ToString();
        if (!auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(auth[7..]), Encoding.UTF8.GetBytes(options.Token));
    }

    public bool Authorized(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments("/api")) return true;
        if (context.Request.Path == "/api/session") return HasBearer(context);
        if (HasBearer(context)) return true;
        var session = context.Request.Cookies["rd_session"];
        if (string.IsNullOrEmpty(session) || !sessions.ContainsKey(session)) return false;
        return !HttpMethods.IsPost(context.Request.Method) || (!string.IsNullOrEmpty(context.Request.Headers.Origin) && CheckOrigin(context));
    }

    public string CreateSession() { var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)); sessions[id] = 0; return id; }

    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        if (!CheckHost(context)) { context.Response.StatusCode = 403; return; }
        if (!CheckOrigin(context)) { context.Response.StatusCode = 403; return; }
        if (!Authorized(context)) { context.Response.StatusCode = 401; return; }
        await next(context);
    }

    private bool MatchesHost(string host, int? port) => port == options.Port && (host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase) || host.Equals("localhost", StringComparison.OrdinalIgnoreCase));
}

