using System.Net;
using RunsReader;

var options = ReaderOptions.Load(args);
var security = new RequestSecurity(options);
var store = new RunsStore(options);
var diffs = new DiffReader(options, store);
var changes = new ChangeStream(options.RunsRoot);
var ingest = new IngestEndpoint(options, changes);
var ptySessions = new PtyRegistry(new PtySessionFactory(options, store, new ShellAuditWriter()));
var pty = new PtyEndpoint(security, store, ptySessions);
var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, options.Port));
builder.Services.AddSingleton(options);
builder.Services.AddSingleton<IRunChangeNotifier>(changes);
builder.Services.AddHostedService<TranscriptCollector>();
builder.Services.AddHostedService<RunRetentionService>();
var app = builder.Build();
app.Use(security.InvokeAsync);
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });
app.Lifetime.ApplicationStopping.Register(() =>
{
    ptySessions.Dispose();
    changes.Dispose();
});
pty.Map(app);
ingest.Map(app);
app.MapPost("/api/session", (HttpContext context) =>
{
    var id = security.CreateSession();
    context.Response.Cookies.Append("rd_session", id, new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Strict, Path = "/", IsEssential = true });
    return Results.Json(new { ok = true });
});
app.MapGet("/api/health", () => Results.Json(new { ok = true, runsRoot = options.RunsRoot, version = typeof(Program).Assembly.GetName().Version?.ToString() ?? "1.0.0" }));
app.MapGet("/api/runs", () => Results.Json(store.ListRuns()));
app.MapGet("/api/runs/{id}", (string id) => Results.Json(store.GetRun(id) ?? new { ok = false }, statusCode: store.GetRun(id) is null ? 404 : 200));
app.MapGet("/api/runs/{id}/events", (string id, int? limit, long? afterOffset) => JsonTail(id, "events.jsonl", limit ?? 250, null, afterOffset));
app.MapGet("/api/runs/{id}/activity", (string id, int? limit, string? before, long? afterOffset) => JsonTail(id, "activity.jsonl", limit ?? 1000, before, afterOffset));
app.MapGet("/api/runs/{id}/plan", (string id) => ResultOrMissing(store.Plan(id)));
app.MapGet("/api/runs/{id}/live/{file}", (string id, string file, int? tailChars, long? offset) => ResultOrMissing(store.Live(id, file, tailChars ?? 60000, offset)));
app.MapGet("/api/runs/{id}/diff", async (string id, CancellationToken ct) => { var result = await diffs.ListAsync(id, ct); return result is null ? Results.NotFound(new { ok = false }) : Results.Json(result, statusCode: result.GetType().GetProperty("ok")?.GetValue(result) as bool? == false ? 404 : 200); });
app.MapGet("/api/runs/{id}/diff/file", async (string id, string path, CancellationToken ct) => ResultOrMissing(await diffs.FileAsync(id, path, ct)));
app.MapGet("/api/stream", (HttpContext context) => { if (!Directory.Exists(options.RunsRoot)) Directory.CreateDirectory(options.RunsRoot); return changes.WatchAsync(context, options.RunsRoot); });
var webRoot = Directory.Exists(Path.Combine(AppContext.BaseDirectory, "wwwroot")) ? Path.Combine(AppContext.BaseDirectory, "wwwroot") : Path.Combine(options.KitRoot, "ai", "tools", "runs-dashboard", "web", "dist");
if (Directory.Exists(webRoot))
{
    // index.html names the hashed asset files of the current build, so the browser must not keep an old copy.
    app.Use(
        async (context, next) =>
        {
            var path = context.Request.Path.Value ?? "";
            if (
                !path.StartsWith("/api", StringComparison.Ordinal)
                && !path.StartsWith("/assets/", StringComparison.Ordinal)
            )
                context.Response.Headers.CacheControl = "no-cache";
            await next(context);
        }
    );
    app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(webRoot) });
    app.UseStaticFiles(new StaticFileOptions { FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(webRoot) });
    app.MapFallback("/{*path:nonfile}", async context => { if (context.Request.Path.StartsWithSegments("/api")) { context.Response.StatusCode = 404; await context.Response.WriteAsJsonAsync(new { ok = false, error = "Not found." }); return; } var index = Path.Combine(webRoot, "index.html"); if (File.Exists(index)) await context.Response.SendFileAsync(index); else { context.Response.StatusCode = 404; } });
}
else app.MapGet("/", () => Results.Text("Runs dashboard web app is not built.", "text/plain"));
app.MapFallback("/api/{*path}", () => Results.Json(new { ok = false, error = "Not found." }, statusCode: 404));
Console.WriteLine($"RunsReader listening on 127.0.0.1:{options.Port}; token file: {options.TokenPath}");
await app.RunAsync();

IResult JsonTail(string id, string file, int limit, string? before = null, long? afterOffset = null)
{
    var result = store.Jsonl(id, file, limit, before, afterOffset);
    return result is null ? Results.NotFound(new { ok = false }) : Results.Json(result);
}
IResult ResultOrMissing(object? result) => result is null ? Results.NotFound(new { ok = false }) : Results.Json(result);
