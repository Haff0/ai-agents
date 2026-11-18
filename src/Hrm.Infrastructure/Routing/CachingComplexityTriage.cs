using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Hrm.Application.Abstractions.Routing;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Routing;

/// <summary>
/// Giảm độ trễ/chi phí triage: cùng (tiêu đề, mô tả, danh sách file) trong thời gian TTL dùng lại kết quả.
/// Chỉ cache kết quả hợp lệ; lỗi/timeout (null) không được cache để lần sau còn cơ hội triage lại.
/// </summary>
public sealed class CachingComplexityTriage : IComplexityTriage
{
    private readonly IComplexityTriage _inner;
    private readonly TimeSpan _ttl;
    private readonly int _maxEntries;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<
        string,
        (TriageResult Result, DateTimeOffset Expires)
    > _cache = new();

    public CachingComplexityTriage(
        IComplexityTriage inner,
        IOptions<RoutingOptions> options,
        TimeProvider? time = null
    )
    {
        _inner = inner;
        _ttl = TimeSpan.FromMinutes(Math.Max(0, options.Value.TriageCacheMinutes));
        _maxEntries = Math.Max(1, options.Value.TriageCacheMaxEntries);
        _time = time ?? TimeProvider.System;
    }

    public async Task<TriageResult?> TriageAsync(RoutingInput input, CancellationToken ct)
    {
        if (_ttl <= TimeSpan.Zero)
            return await _inner.TriageAsync(input, ct).ConfigureAwait(false);

        var key = Key(input);
        var now = _time.GetUtcNow();
        if (_cache.TryGetValue(key, out var hit) && hit.Expires > now)
            return hit.Result;

        var result = await _inner.TriageAsync(input, ct).ConfigureAwait(false);
        if (result is not null)
        {
            if (_cache.Count >= _maxEntries)
                Evict(now);
            _cache[key] = (result, now + _ttl);
        }
        return result;
    }

    private void Evict(DateTimeOffset now)
    {
        foreach (var kv in _cache)
            if (kv.Value.Expires <= now)
                _cache.TryRemove(kv.Key, out _);
        if (_cache.Count >= _maxEntries)
            _cache.Clear();
    }

    private static string Key(RoutingInput input)
    {
        var sb = new StringBuilder();
        sb.Append(input.Title).Append('\0').Append(input.Description).Append('\0');
        foreach (var f in input.FilesScope ?? Array.Empty<string>())
            sb.Append(f).Append('\n');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }
}
