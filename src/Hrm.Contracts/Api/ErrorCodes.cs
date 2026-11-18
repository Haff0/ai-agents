namespace Hrm.Contracts.Api;

/// <summary>Stable public identifiers. Additive codes are allowed; clients must handle unknown codes.</summary>
public static class ErrorCodes
{
    public const string InvalidRequest = "request.invalid";
    public const string ValidationFailed = "validation.failed";
    public const string AuthenticationRequired = "authentication.required";
    public const string Forbidden = "authorization.forbidden";
    public const string NotFound = "request.not_found";
    public const string WorkRequestNotFound = "work_request.not_found";
    public const string WorkRequestInvalidState = "work_request.invalid_state";
    public const string ProjectNotFound = "project.not_found";
    public const string Conflict = "request.conflict";
    public const string Unprocessable = "request.unprocessable";
    public const string RateLimited = "rate_limit.exceeded";
    public const string QuotaExceeded = "quota.exceeded";
    public const string SubscriptionLimitExceeded = "subscription.limit_exceeded";
    public const string InternalError = "server.internal_error";
    public const string Unavailable = "service.unavailable";
    public const string MethodNotAllowed = "request.method_not_allowed";
    public const string UnsupportedMediaType = "request.unsupported_media_type";
    public const string PayloadTooLarge = "request.too_large";
    public const string UnsupportedApiVersion = "api_version.unsupported";
    public const string InvalidCursor = "pagination.invalid_cursor";
    public const string InvalidLimit = "pagination.invalid_limit";

    public static IReadOnlyList<string> All { get; } =
        typeof(ErrorCodes)
            .GetFields(
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static
            )
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .Order(StringComparer.Ordinal)
            .ToArray();
}
