using System.Text.Json;
using Hrm.Application.Abstractions.Security;
using Hrm.Contracts.Api;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;

namespace Hrm.Api.Contract;

public static class ProblemContract
{
    public const string MediaType = "application/problem+json";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static ProblemDetails Create(
        HttpContext context,
        int status,
        ProblemDetails? original = null,
        string? errorCode = null
    )
    {
        var problem = original ?? new ProblemDetails();
        var legacyCode = problem.Extensions.TryGetValue("code", out var codeValue)
            ? codeValue as string
            : null;
        var requestedCode = problem.Extensions.TryGetValue("errorCode", out var requestedValue)
            ? requestedValue as string
            : null;
        errorCode ??=
            requestedCode is not null && ErrorCodes.All.Contains(requestedCode)
                ? requestedCode
                : Code(context, status, problem is ValidationProblemDetails, legacyCode);
        var redactor = context.RequestServices.GetService<IOutputRedactor>();
        problem.Status = status;
        problem.Type =
            "https://github.com/Haff0/AI-Tool-Management/blob/main/documentation/api/api-contract.md#"
            + errorCode;
        problem.Title =
            status >= 500
                ? ReasonPhrases.GetReasonPhrase(status)
                : Safe(redactor, problem.Title ?? ReasonPhrases.GetReasonPhrase(status), 500);
        problem.Detail =
            status >= 500 ? null
            : problem.Detail is null ? null
            : Safe(redactor, problem.Detail, 2000);
        problem.Instance = context.Request.Path;
        problem.Extensions.Clear();
        problem.Extensions["errorCode"] = errorCode;
        problem.Extensions["traceId"] = context.TraceIdentifier;
        if (legacyCode is "QuotaExceeded" or "SubscriptionLimitExceeded")
            problem.Extensions["code"] = legacyCode;
        if (problem is ValidationProblemDetails validation)
            SanitizeValidationErrors(validation, status, redactor);
        return problem;
    }

    private static string Safe(IOutputRedactor? redactor, string value, int max)
    {
        var safe = redactor?.Redact(value) ?? value;
        return safe[..Math.Min(safe.Length, max)];
    }

    /// <summary>Lỗi 5xx không lộ chi tiết validation; còn lại giữ tối đa 5 thông điệp mỗi trường, đã che dữ liệu nhạy cảm và cắt độ dài.</summary>
    private static void SanitizeValidationErrors(
        ValidationProblemDetails validation,
        int status,
        IOutputRedactor? redactor
    )
    {
        if (status >= 500)
        {
            validation.Errors.Clear();
            return;
        }
        foreach (var key in validation.Errors.Keys.ToArray())
            validation.Errors[key] = validation
                .Errors[key]
                .Take(5)
                .Select(m => Safe(redactor, m, 300))
                .ToArray();
    }

    public static async Task WriteAsync(
        HttpContext context,
        int status,
        string? errorCode = null,
        ProblemDetails? original = null
    )
    {
        if (context.Response.HasStarted)
            return;
        context.Response.StatusCode = status;
        context.Response.ContentType = MediaType;
        context.Response.Headers.CacheControl = "no-store";
        await JsonSerializer.SerializeAsync(
            context.Response.Body,
            Create(context, status, original, errorCode),
            Json,
            context.RequestAborted
        );
    }

    public static string Code(
        HttpContext context,
        int status,
        bool validation = false,
        string? legacy = null
    )
    {
        var segments =
            context.Request.Path.Value?.Split('/', StringSplitOptions.RemoveEmptyEntries) ?? [];
        var work = segments.Contains("work-requests", StringComparer.OrdinalIgnoreCase);
        return status switch
        {
            400 when validation => ErrorCodes.ValidationFailed,
            400
            or 404
                when segments.Length > 1
                    && System.Text.RegularExpressions.Regex.IsMatch(
                        segments[1],
                        "^v[0-9]",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase
                            | System.Text.RegularExpressions.RegexOptions.CultureInvariant
                    )
                    && !LegacyRouteHeadersMiddleware.IsV1(context.Request) =>
                ErrorCodes.UnsupportedApiVersion,
            400 => ErrorCodes.InvalidRequest,
            401 => ErrorCodes.AuthenticationRequired,
            403 => ErrorCodes.Forbidden,
            404 when work => ErrorCodes.WorkRequestNotFound,
            404 when segments.Contains("projects", StringComparer.OrdinalIgnoreCase) =>
                ErrorCodes.ProjectNotFound,
            404 => ErrorCodes.NotFound,
            405 => ErrorCodes.MethodNotAllowed,
            409 when work => ErrorCodes.WorkRequestInvalidState,
            409 => ErrorCodes.Conflict,
            413 => ErrorCodes.PayloadTooLarge,
            415 => ErrorCodes.UnsupportedMediaType,
            422 => ErrorCodes.Unprocessable,
            429 when legacy == "QuotaExceeded" => ErrorCodes.QuotaExceeded,
            429 when legacy == "SubscriptionLimitExceeded" => ErrorCodes.SubscriptionLimitExceeded,
            429 => ErrorCodes.RateLimited,
            503 => ErrorCodes.Unavailable,
            >= 500 => ErrorCodes.InternalError,
            _ => ErrorCodes.InvalidRequest,
        };
    }
}
