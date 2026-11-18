using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Hrm.Application.Abstractions.Laya;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Laya;

public sealed class LayaHttpClient : ILayaClient
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true,
    };

    private readonly HttpClient _http;
    private readonly ILogger<LayaHttpClient> _logger;

    public LayaHttpClient(HttpClient http, IOptions<LayaOptions> options, ILogger<LayaHttpClient> logger)
    {
        _http = http;
        _logger = logger;
        _http.BaseAddress = new Uri(options.Value.BaseUrl.TrimEnd('/') + "/");
        _http.Timeout = TimeSpan.FromMilliseconds(Math.Max(500, options.Value.TimeoutMs));
        if (!string.IsNullOrWhiteSpace(options.Value.ApiKey))
            _http.DefaultRequestHeaders.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", options.Value.ApiKey);
    }

    public async Task<LayaAskResponse?> AskAsync(LayaAskRequest request, CancellationToken ct)
    {
        try
        {
            using var response = await _http.PostAsJsonAsync("ask", request, JsonOpts, ct);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogDebug("Laya /ask returned {Status}", response.StatusCode);
                return null;
            }
            return await response.Content.ReadFromJsonAsync<LayaAskResponse>(JsonOpts, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException or JsonException)
        {
            _logger.LogDebug(ex, "Laya /ask unavailable");
            return null;
        }
    }

    public async Task<bool> IsHealthyAsync(CancellationToken ct)
    {
        try
        {
            using var response = await _http.GetAsync("health", ct);
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }
}
