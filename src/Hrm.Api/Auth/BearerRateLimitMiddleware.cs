using System.Globalization;
using Hrm.Api.Contract;

namespace Hrm.Api.Auth;

public readonly record struct BearerRateLimitDecision(bool IsAcquired, int RetryAfterSeconds = 0);

/// <summary>Fixed-window process-local, chỉ lưu hash/count/expiry, đầy thì từ chối partition mới.</summary>
public sealed class BearerRateLimitState
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
    private const int PruneBatchSize = 256;
    private readonly object _gate = new();
    private readonly Dictionary<string, WindowState> _windows = new(StringComparer.Ordinal);
    private readonly PriorityQueue<(string Key, DateTimeOffset Expiry), DateTimeOffset> _expiry =
        new();
    private readonly int _ipLimit;
    private readonly int _pairLimit;
    private readonly int _capacity;
    private readonly TimeProvider _time;

    public BearerRateLimitState(RateLimitSettings settings, TimeProvider? time = null)
    {
        var errors = settings.BearerValidationErrors();
        if (errors.Count != 0)
            throw new ArgumentException(string.Join(" ", errors), nameof(settings));
        _ipLimit = settings.BearerIpPermitPerMinute;
        _pairLimit = settings.PermitPerMinute;
        _capacity = settings.BearerMaxTrackedPartitions;
        _time = time ?? TimeProvider.System;
    }

    public int TrackedPartitions
    {
        get
        {
            lock (_gate)
                return _windows.Count;
        }
    }

    public BearerRateLimitDecision TryAcquire(string ipHash, string credentialFingerprint)
    {
        if (ipHash.Length != 64 || credentialFingerprint.Length != 64)
            throw new ArgumentException("Bearer partitions require SHA-256 fingerprints.");
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            PruneExpired(now);
            var ipKey = "ip:" + ipHash;
            var ip = GetOrCreate(ipKey, now);
            if (ip is null)
                return new(false, 60);
            if (ip.Count >= _ipLimit)
                return new(false, Retry(ip.Expiry, now));
            ip.Count++;

            var pair = GetOrCreate("pair:" + ipHash + ":" + credentialFingerprint, now);
            if (pair is null)
                return new(false, 60);
            if (pair.Count >= _pairLimit)
                return new(false, Retry(pair.Expiry, now));
            pair.Count++;
            return new(true);
        }
    }

    private WindowState? GetOrCreate(string key, DateTimeOffset now)
    {
        if (_windows.TryGetValue(key, out var state))
        {
            if (state.Expiry > now)
                return state;
            _windows.Remove(key);
        }
        if (_windows.Count >= _capacity)
            return null;
        var created = new WindowState(now + Window);
        _windows.Add(key, created);
        _expiry.Enqueue((key, created.Expiry), created.Expiry);
        return created;
    }

    private void PruneExpired(DateTimeOffset now)
    {
        for (
            var i = 0;
            i < PruneBatchSize && _expiry.TryPeek(out var item, out var expiry) && expiry <= now;
            i++
        )
        {
            _expiry.Dequeue();
            if (_windows.TryGetValue(item.Key, out var state) && state.Expiry == item.Expiry)
                _windows.Remove(item.Key);
        }
    }

    private static int Retry(DateTimeOffset expiry, DateTimeOffset now) =>
        (int)Math.Clamp(Math.Ceiling((expiry - now).TotalSeconds), 1, 60);

    private sealed class WindowState(DateTimeOffset expiry)
    {
        public DateTimeOffset Expiry { get; } = expiry;
        public int Count { get; set; }
    }
}

public sealed class BearerRateLimitMiddleware(
    RequestDelegate next,
    BearerRequestClassifier classifier,
    BearerRateLimitState state
)
{
    public async Task InvokeAsync(HttpContext http)
    {
        if (http.Request.Path.StartsWithSegments("/health") || !classifier.IsBearerSelected(http))
        {
            await next(http);
            return;
        }
        var header = BearerRequestClassifier.ParseHeader(http.Request);
        var decision = state.TryAcquire(
            BearerRequestClassifier.Hash(http.Connection.RemoteIpAddress?.ToString() ?? "unknown"),
            header.Fingerprint()
        );
        if (!decision.IsAcquired)
        {
            http.Response.Headers.RetryAfter = decision.RetryAfterSeconds.ToString(
                CultureInfo.InvariantCulture
            );
            await ProblemContract.WriteAsync(http, StatusCodes.Status429TooManyRequests);
            return;
        }
        await next(http);
    }
}
