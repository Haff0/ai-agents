using Hrm.Infrastructure.GitHost;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Hrm.Application.Abstractions.Issues;

namespace Hrm.Infrastructure.Issues;

/// <summary>One attempt per call: retries belong to the durable queue, so an uncertain POST is deduplicated first.</summary>
public sealed class IssueTrackerClient(IHttpClientFactory factory)
{
    public const string HttpClientName = "IssueTrackers";
    public async Task<JsonDocument?> GetAsync(IssueConnection connection, string path, CancellationToken ct, bool missingIsNull = false)
        => await SendAsync(connection, HttpMethod.Get, path, null, ct, missingIsNull);
    public async Task<JsonDocument?> SendAsync(IssueConnection connection, HttpMethod method, string path, object? body, CancellationToken ct, bool missingIsNull = false)
    {
        if (path.StartsWith('/') || path.Contains("..", StringComparison.Ordinal) || Uri.TryCreate(path, UriKind.Absolute, out _))
            throw new InvalidOperationException("Tracker path must be relative.");
        var endpoint = connection.System == "github" ? new Uri("https://api.github.com/") : new Uri(connection.SiteUrl.TrimEnd('/') + "/");
        using var request = new HttpRequestMessage(method, new Uri(endpoint, path));
        if (connection.System == "github")
        {
            GitHubApiHeaders.Apply(request, connection.ApiToken, "Hrm-IssueIntake/1.0");
        }
        else
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(connection.Email + ":" + connection.ApiToken)));
            request.Headers.UserAgent.ParseAdd("Hrm-IssueIntake/1.0");
        }
        if (body is not null) request.Content = JsonContent.Create(body);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var response = await factory.CreateClient(HttpClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (response.StatusCode == HttpStatusCode.NotFound && missingIsNull) return null;
        if (!response.IsSuccessStatusCode)
        {
            var hint = response.Headers.RetryAfter?.Delta;
            if (response.Headers.RetryAfter?.Date is { } date) hint = date - DateTimeOffset.UtcNow;
            var retry = (int)response.StatusCode >= 500 || response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout or HttpStatusCode.Conflict
                || response.StatusCode == HttpStatusCode.Forbidden && (hint is not null || response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining) && remaining.Contains("0"));
            throw new IssueTrackerException(retry, (int)response.StatusCode, hint);
        }
        if (response.StatusCode == HttpStatusCode.NoContent) return null;
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var memory = new MemoryStream(); var buffer = new byte[16384]; int read;
        while ((read = await stream.ReadAsync(buffer, timeout.Token)) > 0)
        {
            if (memory.Length + read > 2 * 1024 * 1024) throw new IssueTrackerException(false);
            memory.Write(buffer, 0, read);
        }
        return memory.Length == 0 ? null : JsonDocument.Parse(memory.ToArray(), new JsonDocumentOptions { MaxDepth = 32 });
    }
}
