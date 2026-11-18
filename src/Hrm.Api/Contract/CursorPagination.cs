using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hrm.Application.Abstractions.Pagination;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Contracts.Api;
using Microsoft.AspNetCore.DataProtection;

namespace Hrm.Api.Contract;

public sealed class CursorRequestException(string message, string errorCode) : Exception(message)
{
    public string ErrorCode { get; } = errorCode;
}

public sealed record CursorSession(
    int Limit,
    string ContextHash,
    DateTime SnapshotUtc,
    DateTime ExpiresUtc,
    DateTime? AfterCreatedUtc = null,
    Guid? AfterId = null,
    string? AfterKey = null,
    string? NativeCursor = null
)
{
    public CursorPosition Position => new(SnapshotUtc, AfterCreatedUtc, AfterId, Limit);
}

public sealed class CursorPagination(IDataProtectionProvider protection, ITenantContext tenant)
{
    private readonly IDataProtector _protector = protection.CreateProtector("Hrm.Api.Cursor.v1");

    private sealed record Envelope(
        int Version,
        string ContextHash,
        DateTime SnapshotUtc,
        DateTime ExpiresUtc,
        DateTime? AfterCreatedUtc,
        Guid? AfterId,
        string? AfterKey,
        string? NativeCursor
    );

    public CursorSession Read(HttpContext http, string scope = "", bool native = false)
    {
        var query = http.Request.Query;
        if (query.ContainsKey("skip") || query.ContainsKey("take"))
            throw new CursorRequestException(
                "Use limit/cursor on v1; legacy offset parameters are supported only on deprecated aliases.",
                ErrorCodes.InvalidRequest
            );
        var limit = ReadLimit(query);
        var hash = ContextHash(http, scope, native);
        var now = DateTime.UtcNow;
        var session = new CursorSession(limit, hash, now, now.AddHours(1));
        if (!query.TryGetValue("cursor", out var token))
            return session;
        if (token.Count != 1 || string.IsNullOrWhiteSpace(token[0]) || token[0]!.Length > 8192)
            throw Invalid();
        return Resume(session, token[0]!, now);
    }

    private static int ReadLimit(IQueryCollection query)
    {
        var limit = 20;
        if (
            query.TryGetValue("limit", out var size)
            && (
                size.Count != 1
                || !int.TryParse(
                    size[0],
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out limit
                )
                || limit is < 1 or > 100
            )
        )
            throw new CursorRequestException("limit must be 1..100.", ErrorCodes.InvalidLimit);
        return limit;
    }

    /// <summary>Băm danh tính, đường dẫn, scope và bộ lọc (trừ limit/cursor): cursor chỉ dùng được cho đúng truy vấn đã phát hành nó.</summary>
    private string ContextHash(HttpContext http, string scope, bool native)
    {
        var filters = http
            .Request.Query.Where(p => p.Key is not ("limit" or "cursor"))
            .OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => new { p.Key, Values = p.Value.ToArray() });
        var context = JsonSerializer.Serialize(
            new
            {
                tenant.TenantId,
                tenant.SubjectId,
                Path = http.Request.Path.Value?.ToLowerInvariant(),
                Scope = scope,
                Filters = filters.ToArray(),
                Native = native,
            }
        );
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(context)));
    }

    /// <summary>Giải mã cursor và tiếp tục từ vị trí đã lưu; mọi lỗi giải mã/không khớp đều là cursor không hợp lệ.</summary>
    private CursorSession Resume(CursorSession session, string token, DateTime now)
    {
        try
        {
            var data = JsonSerializer.Deserialize<Envelope>(_protector.Unprotect(token));
            if (
                data is null
                || data.Version != 1
                || data.ContextHash != session.ContextHash
                || data.ExpiresUtc <= now
                || data.SnapshotUtc > now
                || (data.AfterCreatedUtc is null) != (data.AfterId is null)
            )
                throw Invalid();
            return session with
            {
                SnapshotUtc = data.SnapshotUtc,
                ExpiresUtc = data.ExpiresUtc,
                AfterCreatedUtc = data.AfterCreatedUtc,
                AfterId = data.AfterId,
                AfterKey = data.AfterKey,
                NativeCursor = data.NativeCursor,
            };
        }
        catch (Exception ex)
            when (ex
                    is CryptographicException
                        or JsonException
                        or FormatException
                        or ArgumentException
            )
        {
            throw Invalid();
        }
    }

    public string Encode(CursorSession session) =>
        _protector.Protect(
            JsonSerializer.Serialize(
                new Envelope(
                    1,
                    session.ContextHash,
                    session.SnapshotUtc,
                    session.ExpiresUtc,
                    session.AfterCreatedUtc,
                    session.AfterId,
                    session.AfterKey,
                    session.NativeCursor
                )
            )
        );

    public PagedResult<T> Page<T>(
        IReadOnlyList<T> rows,
        CursorSession session,
        Func<T, DateTime> created,
        Func<T, Guid> id
    )
    {
        var items = rows.Take(session.Limit).ToArray();
        var next =
            rows.Count > session.Limit && items.Length > 0
                ? Encode(
                    session with
                    {
                        AfterCreatedUtc = created(items[^1]),
                        AfterId = id(items[^1]),
                    }
                )
                : null;
        return new(items, next);
    }

    public PagedResult<object> Materialized(IEnumerable<object> source, CursorSession session)
    {
        static DateTime Created(object row) =>
            (
                row.GetType().GetProperty("CreatedUtc")?.GetValue(row)
                ?? row.GetType().GetProperty("AddedUtc")?.GetValue(row)
            )
                is DateTime time
                ? time
                : DateTime.MinValue;
        static string Key(object row) =>
            (
                row.GetType().GetProperty("Id")?.GetValue(row)
                ?? row.GetType().GetProperty("SubjectId")?.GetValue(row)
                ?? row.GetType().GetProperty("Name")?.GetValue(row)
            )?.ToString()
            ?? Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(row)))
            );
        var sorted = source
            .Where(r => Created(r) <= session.SnapshotUtc)
            .OrderByDescending(Created)
            .ThenByDescending(Key, StringComparer.Ordinal);
        var rows = sorted
            .Where(r =>
                session.AfterKey is null
                || Created(r) < session.AfterCreatedUtc
                || Created(r) == session.AfterCreatedUtc
                    && string.CompareOrdinal(Key(r), session.AfterKey) < 0
            )
            .Take(session.Limit + 1)
            .ToArray();
        var items = rows.Take(session.Limit).ToArray();
        var next =
            rows.Length > session.Limit
                ? Encode(
                    session with
                    {
                        AfterCreatedUtc = Created(items[^1]),
                        AfterId = Guid.Empty,
                        AfterKey = Key(items[^1]),
                    }
                )
                : null;
        return new(items, next);
    }

    private static CursorRequestException Invalid() =>
        new(
            "cursor is invalid, expired or belongs to another identity/query. Restart pagination.",
            ErrorCodes.InvalidCursor
        );
}
