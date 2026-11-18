using System.Collections.Concurrent;
using System.Text.Json;

namespace Hrm.Infrastructure.Chat.Teams;

/// <summary>
/// Process-wide state for the Teams adapter: app access tokens (refreshed before expiry), the Bot Connector signing
/// keys (refreshed at least daily, as the documentation requires) and the last verified service URL per connection.
/// Tokens are held in memory only and never logged.
/// </summary>
public sealed class TeamsTokenCache
{
    private readonly ConcurrentDictionary<string, (string Token, DateTime ExpiresUtc)> _tokens =
        new();
    private readonly ConcurrentDictionary<string, string> _serviceUrls = new();
    private readonly SemaphoreSlim _keyLock = new(1, 1);
    private IReadOnlyDictionary<string, JsonElement> _keys = new Dictionary<string, JsonElement>();
    private DateTime _keysFetchedUtc = DateTime.MinValue;

    public string? Get(string key, DateTime nowUtc) =>
        _tokens.TryGetValue(key, out var entry) && entry.ExpiresUtc > nowUtc.AddMinutes(5)
            ? entry.Token
            : null;

    public void Set(string key, string token, DateTime expiresUtc) =>
        _tokens[key] = (token, expiresUtc);

    public string? ServiceUrl(string connectionId) =>
        _serviceUrls.TryGetValue(connectionId, out var url) ? url : null;

    public void SetServiceUrl(string connectionId, string url) => _serviceUrls[connectionId] = url;

    /// <summary>Returns the signing key for <paramref name="kid"/>, refreshing the key set when stale or unknown.</summary>
    public async Task<JsonElement?> KeyAsync(
        string kid,
        DateTime nowUtc,
        Func<CancellationToken, Task<IReadOnlyDictionary<string, JsonElement>>> load,
        CancellationToken ct
    )
    {
        if (
            nowUtc - _keysFetchedUtc < TimeSpan.FromHours(24)
            && _keys.TryGetValue(kid, out var hit)
        )
            return hit;
        await _keyLock.WaitAsync(ct);
        try
        {
            // A new key may appear at any time; refetch at most once every few minutes for unknown kids.
            if (
                nowUtc - _keysFetchedUtc >= TimeSpan.FromHours(24)
                || (!_keys.ContainsKey(kid) && nowUtc - _keysFetchedUtc >= TimeSpan.FromMinutes(5))
            )
            {
                _keys = await load(ct);
                _keysFetchedUtc = nowUtc;
            }
            return _keys.TryGetValue(kid, out var key) ? key : null;
        }
        finally
        {
            _keyLock.Release();
        }
    }
}
