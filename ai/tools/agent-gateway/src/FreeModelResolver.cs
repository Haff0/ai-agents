using System.Globalization;
using System.Text.Json;
using ConnectAI.Abstractions;

namespace AgentGateway;

/// <summary>
/// Picks a model that costs nothing from an OpenAI-compatible <c>/models</c> list (OpenRouter publishes prices there).
/// A model counts as free only when both its prompt and completion price are zero, or it is the provider's own free router.
/// </summary>
public sealed class FreeModelResolver(
    IReadOnlyDictionary<string, AiConnectionOptions> connections,
    HttpClient http,
    TimeProvider clock
)
{
    private const string FreeRouterId = "openrouter/free";

    public async Task<string?> ResolveAsync(
        string connectionName,
        PolicyOptions policy,
        GatewayState state,
        CancellationToken ct
    )
    {
        var now = clock.GetUtcNow().UtcDateTime;
        if (state.CachedFreeModel(connectionName, now) is { } cached)
            return cached;
        if (!connections.TryGetValue(connectionName, out var connection))
            return null;

        var ids = await ListFreeModelsAsync(connection, ct);
        var chosen = Choose(ids, policy.FreeModelPreference);
        if (chosen is not null)
            state.CacheFreeModel(
                connectionName,
                chosen,
                now.AddHours(Math.Max(1, policy.FreeModelCacheHours))
            );
        return chosen;
    }

    public static string? Choose(IReadOnlyList<string> freeIds, IReadOnlyList<string> preference)
    {
        foreach (var prefix in preference)
        {
            var match = freeIds.FirstOrDefault(id =>
                id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            );
            if (match is not null)
                return match;
        }
        return freeIds.FirstOrDefault();
    }

    private async Task<List<string>> ListFreeModelsAsync(
        AiConnectionOptions connection,
        CancellationToken ct
    )
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            connection.BaseUrl.TrimEnd('/') + "/models"
        );
        var key = Environment.GetEnvironmentVariable(connection.ApiKeyEnv);
        if (!string.IsNullOrWhiteSpace(key))
            request.Headers.Authorization = new("Bearer", key);

        try
        {
            using var response = await http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                return new List<string>();
            await using var body = await response.Content.ReadAsStreamAsync(ct);
            using var document = await JsonDocument.ParseAsync(body, cancellationToken: ct);
            return ReadFreeIds(document.RootElement);
        }
        catch (Exception ex)
            when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new List<string>();
        }
    }

    private static List<string> ReadFreeIds(JsonElement root)
    {
        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            return new List<string>();
        return data.EnumerateArray()
            .Where(IsFree)
            .Select(model => model.GetProperty("id").GetString()!)
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static bool IsFree(JsonElement model)
    {
        if (!model.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String)
            return false;
        if (string.Equals(id.GetString(), FreeRouterId, StringComparison.OrdinalIgnoreCase))
            return true;
        return model.TryGetProperty("pricing", out var pricing)
            && IsZero(pricing, "prompt")
            && IsZero(pricing, "completion");
    }

    private static bool IsZero(JsonElement pricing, string name) =>
        pricing.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
        && decimal.TryParse(
            value.GetString(),
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out var price
        )
        && price == 0m;
}
