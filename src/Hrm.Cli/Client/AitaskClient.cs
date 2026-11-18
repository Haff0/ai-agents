using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Hrm.Contracts.WorkRequests;

namespace Hrm.Cli.Client;

/// <summary>
/// HttpClient có kiểu cho API WorkRequest (plan 001/006). Mọi lỗi HTTP/mạng được đổi thành <see cref="ApiError"/>
/// với thông báo dễ hiểu; API key chỉ đi vào header <c>X-Api-Key</c>, không bao giờ vào URL hay thông báo lỗi.
/// </summary>
public sealed class AitaskClient
{
    private const int MaxDetailChars = 300;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };
    private static readonly string UserAgent =
        $"aitask/{typeof(AitaskClient).Assembly.GetName().Version?.ToString(3) ?? "0"}";

    private readonly HttpClient _http;
    private readonly Uri _baseUri;
    private readonly string? _apiKey;

    public AitaskClient(HttpClient http, Uri baseUri, string? apiKey)
    {
        _http = http;
        _baseUri = NormalizeBase(baseUri);
        _apiKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey;
    }

    /// <summary>Quá thời gian này không nhận được byte nào (kể cả heartbeat) thì coi luồng SSE là đã đứt.</summary>
    public TimeSpan SseIdleTimeout { get; init; } = TimeSpan.FromSeconds(60);

    public Task<ApiResult<CreatedWorkRequest>> CreateAsync(
        CreateWorkRequestBody body,
        string idempotencyKey,
        CancellationToken ct
    ) =>
        SendAsync<CreatedWorkRequest>(
            HttpMethod.Post,
            ApiContract.WorkRequestsPath,
            JsonContent.Create(body, options: JsonOptions),
            idempotencyKey,
            ct
        );

    public Task<ApiResult<PlanPreviewResult>> PreviewAsync(
        CreateWorkRequestBody body,
        CancellationToken ct
    ) =>
        SendAsync<PlanPreviewResult>(
            HttpMethod.Post,
            ApiContract.WorkRequestsPath + "/preview",
            JsonContent.Create(body, options: JsonOptions),
            null,
            ct
        );

    public Task<ApiResult<WorkRequestPage>> ListAsync(
        WorkRequestState? status,
        int skip,
        int take,
        CancellationToken ct
    )
    {
        var query = new StringBuilder(
            $"?skip={skip.ToString(CultureInfo.InvariantCulture)}&take={take.ToString(CultureInfo.InvariantCulture)}"
        );
        if (status is not null)
            query.Append("&status=").Append(status);
        return SendAsync<WorkRequestPage>(
            HttpMethod.Get,
            ApiContract.LegacyWorkRequestsPath + query,
            null,
            null,
            ct
        );
    }

    /// <summary>Canonical v1 collection. Preserve nextCursor unchanged and keep filters stable.</summary>
    public Task<ApiResult<Hrm.Contracts.Api.PagedResult<WorkRequestSummary>>> ListPageAsync(
        WorkRequestState? status,
        int limit,
        string? cursor,
        CancellationToken ct
    )
    {
        var query = "?limit=" + limit.ToString(CultureInfo.InvariantCulture);
        if (status is not null)
            query += "&status=" + Uri.EscapeDataString(status.ToString()!);
        if (cursor is not null)
            query += "&cursor=" + Uri.EscapeDataString(cursor);
        return SendAsync<Hrm.Contracts.Api.PagedResult<WorkRequestSummary>>(
            HttpMethod.Get,
            ApiContract.WorkRequestsPath + query,
            null,
            null,
            ct
        );
    }

    public Task<ApiResult<WorkRequestDetail>> GetAsync(Guid id, CancellationToken ct) =>
        SendAsync<WorkRequestDetail>(
            HttpMethod.Get,
            $"{ApiContract.WorkRequestsPath}/{id:D}",
            null,
            null,
            ct
        );

    public Task<ApiResult<AcceptedWorkRequest>> CancelAsync(Guid id, CancellationToken ct) =>
        SendAsync<AcceptedWorkRequest>(
            HttpMethod.Post,
            $"{ApiContract.WorkRequestsPath}/{id:D}/cancel",
            null,
            null,
            ct
        );

    /// <param name="newRequest"><c>true</c>: tạo WorkRequest mới; <c>false</c>: chạy lại trên request cũ.</param>
    public Task<ApiResult<AcceptedWorkRequest>> RetryAsync(
        Guid id,
        bool newRequest,
        CancellationToken ct
    )
    {
        var mode = newRequest ? RetryModeNames.NewRequest : RetryModeNames.Requeue;
        return SendAsync<AcceptedWorkRequest>(
            HttpMethod.Post,
            $"{ApiContract.WorkRequestsPath}/{id:D}/retry?mode={mode}",
            null,
            null,
            ct
        );
    }

    /// <summary>Kiểm tra URL + API key bằng một lời gọi đọc nhẹ. <c>null</c> nghĩa là hợp lệ.</summary>
    public async Task<ApiError?> PingAsync(CancellationToken ct) =>
        (await ListPageAsync(null, 1, null, ct)).Error;

    /// <summary>
    /// Mở một kết nối SSE tới <c>GET {id}/events</c> và gọi <paramref name="onEvent"/> cho mỗi sự kiện <c>status</c>
    /// (đối số: sự kiện đã parse và JSON gốc). <paramref name="onEvent"/> trả <c>false</c> để dừng.
    /// Trả <c>null</c> khi luồng kết thúc bình thường (server đóng hoặc callback dừng); ngược lại trả lỗi.
    /// Không tự kết nối lại — việc đó thuộc <see cref="StatusWatcher"/>.
    /// </summary>
    public async Task<ApiError?> StreamStatusAsync(
        Guid id,
        Func<WorkRequestStatusEvent, string, bool> onEvent,
        CancellationToken ct
    )
    {
        using var req = NewRequest(
            HttpMethod.Get,
            $"{ApiContract.WorkRequestsPath}/{id:D}/events",
            null,
            null
        );
        req.Headers.Accept.ParseAdd("text/event-stream");
        try
        {
            using var res = await _http.SendAsync(
                req,
                HttpCompletionOption.ResponseHeadersRead,
                ct
            );
            if (!res.IsSuccessStatusCode)
                return await ErrorFromAsync(res, ct);
            if (res.Content.Headers.ContentType?.MediaType != "text/event-stream")
                return new ApiError(
                    ApiErrorKind.Unexpected,
                    "the API did not return an event stream (is the URL correct?)."
                );

            await using var stream = await res.Content.ReadAsStreamAsync(ct);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            await foreach (var message in SseReader.ReadAsync(reader, SseIdleTimeout, ct))
            {
                if (message.Event != "status")
                    continue;
                WorkRequestStatusEvent? ev;
                try
                {
                    ev = JsonSerializer.Deserialize<WorkRequestStatusEvent>(
                        message.Data,
                        JsonOptions
                    );
                }
                catch (JsonException)
                {
                    continue;
                } // sự kiện hỏng: bỏ qua, chờ sự kiện kế tiếp
                if (ev is null)
                    continue;
                if (!onEvent(ev, message.Data))
                    return null;
            }
            return null;
        }
        catch (Exception ex) when (ToNetworkError(ex, ct) is { } error)
        {
            return error;
        }
    }

    // ---------- PlanRun (plan 055)

    private static string PlanPath(Guid project, string suffix = "") =>
        $"api/v1/projects/{project:D}/plan-runs{suffix}";

    public Task<ApiResult<PlanRunDetailDto>> CreatePlanRunAsync(
        Guid project,
        CreatePlanRunRequest body,
        CancellationToken ct
    ) =>
        SendAsync<PlanRunDetailDto>(
            HttpMethod.Post,
            PlanPath(project),
            JsonContent.Create(body, options: JsonOptions),
            null,
            ct
        );

    public Task<ApiResult<PlanRunDetailDto>> GetPlanRunAsync(
        Guid project,
        Guid id,
        int? dagVersion,
        CancellationToken ct
    ) =>
        SendAsync<PlanRunDetailDto>(
            HttpMethod.Get,
            PlanPath(project, $"/{id:D}" + (dagVersion is null ? "" : $"?dagVersion={dagVersion}")),
            null,
            null,
            ct
        );

    public Task<ApiResult<IReadOnlyList<PlanRunSummaryDto>>> ListPlanRunsAsync(
        Guid project,
        CancellationToken ct
    ) =>
        SendAsync<IReadOnlyList<PlanRunSummaryDto>>(
            HttpMethod.Get,
            PlanPath(project),
            null,
            null,
            ct
        );

    /// <param name="action">
    /// <c>approve|reject</c> (cần <paramref name="body"/> có expectedHash), <c>pause|resume|cancel|replan</c>,
    /// hoặc <c>packages/{id}/retry|skip</c>.
    /// </param>
    public Task<ApiResult<PlanRunDetailDto>> PlanRunActionAsync(
        Guid project,
        Guid id,
        string action,
        object? body,
        CancellationToken ct
    ) =>
        SendAsync<PlanRunDetailDto>(
            HttpMethod.Post,
            PlanPath(project, $"/{id:D}/{action}"),
            JsonContent.Create(body ?? new { }, options: JsonOptions),
            null,
            ct
        );

    public Task<ApiResult<IReadOnlyList<PlanPackageFileDto>>> ExportPlanPackagesAsync(
        Guid project,
        Guid id,
        int? version,
        CancellationToken ct
    ) =>
        SendAsync<IReadOnlyList<PlanPackageFileDto>>(
            HttpMethod.Get,
            PlanPath(
                project,
                $"/{id:D}/packages/export" + (version is null ? "" : $"?version={version}")
            ),
            null,
            null,
            ct
        );

    public Task<ApiResult<PlanRunDetailDto>> ImportPlanPackagesAsync(
        Guid project,
        Guid id,
        ImportPlanPackagesRequest body,
        CancellationToken ct
    ) =>
        SendAsync<PlanRunDetailDto>(
            HttpMethod.Post,
            PlanPath(project, $"/{id:D}/packages/import"),
            JsonContent.Create(body, options: JsonOptions),
            null,
            ct
        );

    /// <summary>
    /// SSE của PlanRun: gọi <paramref name="onEvent"/> cho mỗi sự kiện (số thứ tự, loại, JSON gốc); trả <c>false</c> để dừng.
    /// Trả <c>null</c> khi luồng kết thúc bình thường.
    /// </summary>
    public async Task<ApiError?> StreamPlanRunEventsAsync(
        Guid project,
        Guid id,
        long after,
        Func<long, string, string, bool> onEvent,
        CancellationToken ct
    )
    {
        using var req = NewRequest(
            HttpMethod.Get,
            PlanPath(project, $"/{id:D}/events?after={after}"),
            null,
            null
        );
        req.Headers.Accept.ParseAdd("text/event-stream");
        try
        {
            using var res = await _http.SendAsync(
                req,
                HttpCompletionOption.ResponseHeadersRead,
                ct
            );
            if (!res.IsSuccessStatusCode)
                return await ErrorFromAsync(res, ct);
            await using var stream = await res.Content.ReadAsStreamAsync(ct);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            await foreach (var message in SseReader.ReadAsync(reader, SseIdleTimeout, ct))
            {
                long sequence = 0;
                try
                {
                    using var doc = JsonDocument.Parse(message.Data);
                    if (doc.RootElement.TryGetProperty("sequence", out var s))
                        sequence = s.GetInt64();
                }
                catch (JsonException)
                {
                    continue;
                }
                if (!onEvent(sequence, message.Event, message.Data))
                    return null;
            }
            return null;
        }
        catch (Exception ex) when (ToNetworkError(ex, ct) is { } error)
        {
            return error;
        }
    }

    private async Task<ApiResult<T>> SendAsync<T>(
        HttpMethod method,
        string relative,
        HttpContent? content,
        string? idempotencyKey,
        CancellationToken ct
    )
    {
        using var req = NewRequest(method, relative, content, idempotencyKey);
        try
        {
            using var res = await _http.SendAsync(req, ct);
            if (!res.IsSuccessStatusCode)
                return ApiResult<T>.Fail(await ErrorFromAsync(res, ct));

            var text = await res.Content.ReadAsStringAsync(ct);
            try
            {
                var value = JsonSerializer.Deserialize<T>(text, JsonOptions);
                if (value is not null)
                    return ApiResult<T>.Ok(value, text);
            }
            catch (JsonException)
            {
                // rơi xuống thông báo chung bên dưới
            }
            return ApiResult<T>.Fail(
                new ApiError(
                    ApiErrorKind.Unexpected,
                    "unexpected response from the API (is the URL correct?).",
                    (int)res.StatusCode
                )
            );
        }
        catch (Exception ex) when (ToNetworkError(ex, ct) is { } error)
        {
            return ApiResult<T>.Fail(error);
        }
    }

    private HttpRequestMessage NewRequest(
        HttpMethod method,
        string relative,
        HttpContent? content,
        string? idempotencyKey
    )
    {
        var req = new HttpRequestMessage(method, new Uri(_baseUri, relative)) { Content = content };
        req.Headers.UserAgent.ParseAdd(UserAgent);
        req.Headers.TryAddWithoutValidation(ApiContract.VersionHeader, ApiContract.Version);
        if (_apiKey is not null)
            req.Headers.TryAddWithoutValidation(ApiContract.ApiKeyHeader, _apiKey);
        if (idempotencyKey is not null)
            req.Headers.TryAddWithoutValidation(ApiContract.IdempotencyKeyHeader, idempotencyKey);
        return req;
    }

    /// <summary>Lỗi kết nối/IO/timeout → <see cref="ApiError"/>; <c>null</c> (không bắt) với huỷ do người dùng và lỗi lập trình.</summary>
    private static ApiError? ToNetworkError(Exception ex, CancellationToken ct) =>
        ex switch
        {
            OperationCanceledException when ct.IsCancellationRequested => null,
            OperationCanceledException => new ApiError(
                ApiErrorKind.Network,
                "the API request timed out."
            ),
            TimeoutException t => new ApiError(ApiErrorKind.Network, t.Message),
            HttpRequestException h => new ApiError(
                ApiErrorKind.Network,
                $"cannot reach the API: {h.InnerException?.Message ?? h.Message}"
            ),
            IOException io => new ApiError(
                ApiErrorKind.Network,
                $"connection to the API was lost: {io.Message}"
            ),
            _ => null,
        };

    private async Task<ApiError> ErrorFromAsync(HttpResponseMessage res, CancellationToken ct)
    {
        var code = (int)res.StatusCode;
        var (title, detail, errorCode, traceId) = await ReadProblemAsync(res, ct);
        var reason = detail ?? title;
        var suffix = reason is null ? string.Empty : $": {reason}";

        var error = res.StatusCode switch
        {
            HttpStatusCode.Unauthorized => new ApiError(
                ApiErrorKind.Unauthorized,
                $"authentication failed ({code}): API key missing or invalid; run 'aitask login' or set AITASK_API_KEY.",
                code
            ),
            HttpStatusCode.Forbidden => new ApiError(
                ApiErrorKind.Unauthorized,
                $"permission denied ({code}): the API key lacks the required scope.",
                code
            ),
            HttpStatusCode.NotFound => new ApiError(
                ApiErrorKind.NotFound,
                "request not found.",
                code
            ),
            HttpStatusCode.Conflict => new ApiError(
                ApiErrorKind.Conflict,
                $"conflict ({code}){suffix}",
                code
            ),
            HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity => new ApiError(
                ApiErrorKind.BadRequest,
                $"the API rejected the request ({code}){suffix}",
                code
            ),
            HttpStatusCode.TooManyRequests => RateLimited(res, code),
            >= HttpStatusCode.InternalServerError => new ApiError(
                ApiErrorKind.Server,
                $"the API failed ({code}){suffix}",
                code
            ),
            _ => new ApiError(ApiErrorKind.Unexpected, $"the API returned {code}{suffix}", code),
        };
        var message =
            error.Message
            + (errorCode is null ? "" : " [" + errorCode + "]")
            + (traceId is null ? "" : " traceId=" + traceId);
        if (_apiKey is { Length: > 0 })
            message = message.Replace(_apiKey, "[REDACTED]", StringComparison.Ordinal);
        return error with { Message = message, ErrorCode = errorCode, TraceId = traceId };
    }

    private static ApiError RateLimited(HttpResponseMessage res, int code)
    {
        TimeSpan? retry = res.Headers.RetryAfter?.Delta;
        if (retry is null && res.Headers.RetryAfter?.Date is { } at)
            retry = at - DateTimeOffset.UtcNow;
        if (retry is { } d && d < TimeSpan.Zero)
            retry = TimeSpan.Zero;

        var message = retry is { } r
            ? $"rate limited by the API ({code}); retry in {Math.Ceiling(r.TotalSeconds):0}s."
            : $"rate limited by the API ({code}).";
        return new ApiError(ApiErrorKind.RateLimited, message, code, retry);
    }

    /// <summary>Đọc ProblemDetails (RFC 7807) nếu có: title, detail và lỗi validation.</summary>
    private async Task<(
        string? Title,
        string? Detail,
        string? ErrorCode,
        string? TraceId
    )> ReadProblemAsync(HttpResponseMessage res, CancellationToken ct)
    {
        try
        {
            var text = await res.Content.ReadAsStringAsync(ct);
            if (string.IsNullOrWhiteSpace(text))
                return (null, null, null, null);
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return (null, null, null, null);

            var title = Str(doc.RootElement, "title");
            var detail = Str(doc.RootElement, "detail");
            if (
                doc.RootElement.TryGetProperty("errors", out var errors)
                && errors.ValueKind == JsonValueKind.Object
            )
            {
                var messages = errors
                    .EnumerateObject()
                    .SelectMany(
                        p =>
                            p.Value.ValueKind == JsonValueKind.Array
                                ? p.Value.EnumerateArray()
                                : Enumerable.Empty<JsonElement>(),
                        (p, m) =>
                            $"{p.Name}: {(m.ValueKind == JsonValueKind.String ? m.GetString() : "Invalid value.")}"
                    )
                    .Take(5);
                var joined = string.Join("; ", messages);
                if (joined.Length > 0)
                    detail = detail is null ? joined : $"{detail} ({joined})";
            }
            return (
                Clip(
                    _apiKey is { Length: > 0 }
                        ? title?.Replace(_apiKey, "[REDACTED]", StringComparison.Ordinal)
                        : title
                ),
                Clip(
                    _apiKey is { Length: > 0 }
                        ? detail?.Replace(_apiKey, "[REDACTED]", StringComparison.Ordinal)
                        : detail
                ),
                Identifier(Str(doc.RootElement, "errorCode")),
                Identifier(Str(doc.RootElement, "traceId"))
            );
        }
        catch (Exception ex) when (ex is JsonException or HttpRequestException or IOException)
        {
            return (null, null, null, null);
        }
    }

    private static string? Identifier(string? value) =>
        value is { Length: > 0 and <= 200 }
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or ':')
            ? value
            : null;

    private static string? Str(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    private static string? Clip(string? text) =>
        text is { Length: > MaxDetailChars } ? text[..MaxDetailChars] + "..." : text;

    /// <summary>Đảm bảo base URI kết thúc bằng '/' để <c>new Uri(base, "api/...")</c> giữ lại path prefix (vd. reverse proxy).</summary>
    private static Uri NormalizeBase(Uri uri) =>
        uri.AbsolutePath.EndsWith('/')
            ? uri
            : new UriBuilder(uri) { Path = uri.AbsolutePath + "/" }.Uri;
}
