using System.Reflection;
using System.Text.RegularExpressions;
using Hrm.Api.Auth;
using Hrm.Contracts.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.OpenApi.Any;
using Microsoft.OpenApi.Models;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Hrm.Api.Contract;

public sealed class ContractOperationFilter : IOperationFilter
{
    /// <summary>Controller (tên route) và action của một operation; tên controller định danh ổn định cho cả base class dùng chung.</summary>
    private sealed record Endpoint(string Controller, string Action)
    {
        public bool Is(string controller, string action) =>
            Controller == controller && Action == action;
    }

    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        var endpoint = ResolveEndpoint(context);
        var (status, type) = ContractResponseCatalog.Success(endpoint.Controller, endpoint.Action);
        var relative = context.ApiDescription.RelativePath ?? "";
        DescribeOperation(operation, endpoint, relative);
        DescribeSecurity(operation, context, endpoint);
        ApplyPathParameters(operation, relative);
        AddHeaderParameters(operation, endpoint);
        var success = AddSuccessResponse(operation, context, status, type);
        ApplySpecialResponses(operation, context, endpoint, success);
        AddErrorResponses(operation, context);
        if (status == 201 || status == 202 && endpoint.Controller == "Index")
            success.Headers["Location"] = new()
            {
                Description = "Resource URL.",
                Schema = new() { Type = "string", Format = "uri-reference" },
            };
        if (ContractResponseCatalog.IsPaged(type))
            AddPaging(operation);
        DeduplicateParameters(operation);
        AddRequestExample(operation, endpoint);
    }

    private static Endpoint ResolveEndpoint(OperationFilterContext context)
    {
        // A shared base class (the chat admin actions) is declared once but served by several controllers, so the
        // routed controller name is the stable identity; the declaring type is only the fallback.
        var controller = context.ApiDescription.ActionDescriptor
            is Microsoft.AspNetCore.Mvc.Controllers.ControllerActionDescriptor routed
            ? routed.ControllerName
            : context.MethodInfo.DeclaringType!.Name.Replace(
                "Controller",
                "",
                StringComparison.Ordinal
            );
        return new Endpoint(controller, context.MethodInfo.Name);
    }

    private static void DescribeOperation(
        OpenApiOperation operation,
        Endpoint endpoint,
        string relative
    )
    {
        var (controller, action) = (endpoint.Controller, endpoint.Action);
        operation.OperationId =
            controller
            + "_"
            + action
            + "_"
            + Regex.Replace(relative.Split('?')[0], "[^a-zA-Z0-9]+", "_");
        operation.Summary ??= controller + ": " + Regex.Replace(action, "([a-z])([A-Z])", "$1 $2");
    }

    /// <summary>Mô tả quyền cần có và yêu cầu bảo mật (API key; webhook của issue tracker dùng chữ ký riêng).</summary>
    private static void DescribeSecurity(
        OpenApiOperation operation,
        OperationFilterContext context,
        Endpoint endpoint
    )
    {
        var auth = context
            .MethodInfo.GetCustomAttributes<AuthorizeAttribute>()
            .Concat(context.MethodInfo.DeclaringType.GetCustomAttributes<AuthorizeAttribute>())
            .Select(a => a.Policy)
            .Where(p => p is not null)
            .Distinct()
            .ToArray();
        operation.Description =
            (operation.Description ?? "")
            + "\n"
            + (
                auth.Length == 0
                    ? "See endpoint authentication requirements."
                    : "Requires X-Api-Key with scopes: "
                        + string.Join(", ", auth)
                        + ". Project membership and tenant isolation also apply."
            );
        var anonymous =
            context.MethodInfo.IsDefined(typeof(AllowAnonymousAttribute))
            || context.MethodInfo.DeclaringType.IsDefined(typeof(AllowAnonymousAttribute));
        operation.Security = anonymous
            ? []
            : [SecurityRequirement(ApiKeyAuthenticationHandler.SchemeName)];
        if (endpoint.Controller == "IssueWebhooks")
            ApplyIssueWebhook(operation, endpoint.Action);
    }

    private static OpenApiSecurityRequirement SecurityRequirement(string schemeId) =>
        new()
        {
            [
                new OpenApiSecurityScheme
                {
                    Reference = new() { Type = ReferenceType.SecurityScheme, Id = schemeId },
                }
            ] = [],
        };

    private static void ApplyIssueWebhook(OpenApiOperation operation, string action)
    {
        operation.RequestBody = new OpenApiRequestBody
        {
            Required = true,
            Description =
                "Raw signed issue-tracker JSON payload; shape is validated by the configured source adapter.",
            Content = new Dictionary<string, OpenApiMediaType>
            {
                ["application/json"] = new()
                {
                    Schema = new() { Type = "object", AdditionalPropertiesAllowed = true },
                },
            },
        };

        operation.Description +=
            " Verify the configured webhook signature before acceptance; payloads never authorize code execution directly.";
        operation.Security =
        [
            SecurityRequirement(action == "Jira" ? "JiraWebhookSignature" : "WebhookSignature"),
        ];
    }

    /// <summary>Chỉ giữ tham số path có trong route; tham số route thiếu thì thêm vào (uuid cho <c>id</c>/<c>*Id</c>), luôn bắt buộc.</summary>
    private static void ApplyPathParameters(OpenApiOperation operation, string relative)
    {
        var pathNames = Regex
            .Matches(relative.Split('?')[0], "\\{([^}]+)\\}")
            .Select(m => m.Groups[1].Value)
            .ToHashSet(StringComparer.Ordinal);
        operation.Parameters = operation
            .Parameters.Where(p => p.In != ParameterLocation.Path || pathNames.Contains(p.Name))
            .ToList();
        foreach (var name in pathNames)
        {
            var parameter = operation.Parameters.FirstOrDefault(p => p.Name == name);
            if (parameter is null)
            {
                parameter = new OpenApiParameter
                {
                    Name = name,
                    Schema = new OpenApiSchema
                    {
                        Type = "string",
                        Format =
                            name.EndsWith("Id", StringComparison.OrdinalIgnoreCase) || name == "id"
                                ? "uuid"
                                : null,
                    },
                };
                operation.Parameters.Add(parameter);
            }
            parameter.In = ParameterLocation.Path;
            parameter.Required = true;
            parameter.Schema.Nullable = false;
        }
    }

    private static void AddHeaderParameters(OpenApiOperation operation, Endpoint endpoint)
    {
        var (controller, action) = (endpoint.Controller, endpoint.Action);
        if (
            controller
            is "WorkRequests"
                or "PlanPreview"
                or "Index"
                or "RunDiagnostics"
                or "CodeSearch"
                or "Cost"
                or "DispatchReports"
        )
            operation.Parameters.Add(
                new OpenApiParameter
                {
                    Name = "X-Project-Id",
                    In = ParameterLocation.Header,
                    Description =
                        "Optional project selection. Must agree with any route/body project; membership is still checked.",
                    Schema = new() { Type = "string", Format = "uuid" },
                }
            );
        if (endpoint.Is("WorkRequests", "Create") || endpoint.Is("Schedules", "RunNow"))
            operation.Parameters.Add(
                new OpenApiParameter
                {
                    Name = "Idempotency-Key",
                    In = ParameterLocation.Header,
                    Required = controller == "Schedules",
                    Description = "Reuse the original key when retrying the same command.",
                    Schema = new() { Type = "string", MaxLength = 200 },
                }
            );
        if (controller == "IssueWebhooks")
            operation.Parameters.Add(
                new OpenApiParameter
                {
                    Name =
                        action == "GitHub" ? "X-GitHub-Delivery" : "X-Atlassian-Webhook-Identifier",
                    In = ParameterLocation.Header,
                    Required = true,
                    Description = "Unique delivery identity supplied by the issue tracker.",
                    Schema = new()
                    {
                        Type = "string",
                        Format = action == "GitHub" ? "uuid" : null,
                        MaxLength = 128,
                    },
                }
            );
    }

    private static OpenApiResponse AddSuccessResponse(
        OpenApiOperation operation,
        OperationFilterContext context,
        int status,
        Type type
    )
    {
        operation.Responses.Clear();
        var success = new OpenApiResponse
        {
            Description =
                status == 204 ? "Completed without a response body." : "Successful response.",
        };
        if (type != typeof(void))
            success.Content["application/json"] = new OpenApiMediaType
            {
                Schema = context.SchemaGenerator.GenerateSchema(type, context.SchemaRepository),
            };
        operation.Responses[status.ToString()] = success;
        return success;
    }

    /// <summary>Phản hồi đặc thù: dry-run của Create, luồng SSE, tải file nhị phân, báo cáo markdown.</summary>
    private static void ApplySpecialResponses(
        OpenApiOperation operation,
        OperationFilterContext context,
        Endpoint endpoint,
        OpenApiResponse success
    )
    {
        if (endpoint.Is("WorkRequests", "Create"))
            operation.Responses["200"] = new OpenApiResponse
            {
                Description = "Dry-run preview, when dryRun is true.",
                Content = new Dictionary<string, OpenApiMediaType>
                {
                    ["application/json"] = new()
                    {
                        Schema = context.SchemaGenerator.GenerateSchema(
                            typeof(Hrm.Contracts.WorkRequests.PlanPreviewResult),
                            context.SchemaRepository
                        ),
                    },
                },
            };
        if (endpoint.Is("WorkRequests", "Events"))
        {
            success.Content.Clear();
            success.Content["text/event-stream"] = new()
            {
                Schema = new() { Type = "string" },
                Example = new OpenApiString("event: status\ndata: {\"status\":\"Completed\"}\n\n"),
            };
        }
        if (endpoint.Is("RunDiagnostics", "Transcript"))
            success.Content["text/event-stream"] = new() { Schema = new() { Type = "string" } };
        if (endpoint.Is("RunDiagnostics", "Download"))
        {
            success.Content.Clear();
            success.Content["application/octet-stream"] = new()
            {
                Schema = new() { Type = "string", Format = "binary" },
            };
        }
        if (endpoint.Is("Cost", "Cost"))
            success.Content["text/markdown"] = new() { Schema = new() { Type = "string" } };
    }

    private static void AddErrorResponses(
        OpenApiOperation operation,
        OperationFilterContext context
    )
    {
        var problem = context.SchemaGenerator.GenerateSchema(
            typeof(ApiProblem),
            context.SchemaRepository
        );
        foreach (var error in ContractResponseCatalog.ErrorStatuses)
        {
            var response = new OpenApiResponse
            {
                Description = ErrorDescription(error),
                Content = new Dictionary<string, OpenApiMediaType>
                {
                    [ProblemContract.MediaType] = new()
                    {
                        Schema = problem,
                        Example = new OpenApiObject
                        {
                            ["type"] = new OpenApiString(
                                "https://github.com/Haff0/AI-Tool-Management/blob/main/documentation/api/api-contract.md#"
                                    + ExampleCode(error)
                            ),
                            ["title"] = new OpenApiString(ErrorDescription(error)),
                            ["status"] = new OpenApiInteger(error),
                            ["errorCode"] = new OpenApiString(ExampleCode(error)),
                            ["traceId"] = new OpenApiString("request-trace-id"),
                        },
                    },
                },
            };
            if (error == 429)
                response.Headers["Retry-After"] = new()
                {
                    Description = "Delay in seconds before retrying, when available.",
                    Schema = new() { Type = "integer", Minimum = 0 },
                };
            operation.Responses[error.ToString()] = response;
        }
    }

    /// <summary>Thay tham số phân trang cũ (skip/take/cursor/limit) bằng cặp <c>limit</c>/<c>cursor</c> chuẩn.</summary>
    private static void AddPaging(OpenApiOperation operation)
    {
        operation.Parameters = operation
            .Parameters.Where(p =>
                p.In != ParameterLocation.Query
                || p.Name is not ("skip" or "take" or "cursor" or "limit")
            )
            .ToList();
        operation.Parameters.Add(
            new()
            {
                Name = "limit",
                In = ParameterLocation.Query,
                Description = "Page size, 1..100. Defaults to 20.",
                Schema = new()
                {
                    Type = "integer",
                    Minimum = 1,
                    Maximum = 100,
                    Default = new OpenApiInteger(20),
                },
            }
        );
        operation.Parameters.Add(
            new()
            {
                Name = "cursor",
                In = ParameterLocation.Query,
                Description =
                    "Opaque nextCursor returned by the previous page. Bound to identity, path and filters; expires after one hour.",
                Schema = new() { Type = "string", MaxLength = 8192 },
            }
        );
        operation.Description +=
            " Collection response uses items/nextCursor. Keep filters unchanged while paging. Order is createdUtc desc, id desc; catalogs use a stable item key. Creation timestamps use the initial watermark; static catalogs use a stable item key.";
    }

    private static void DeduplicateParameters(OpenApiOperation operation) =>
        operation.Parameters = operation
            .Parameters.GroupBy(p =>
                p.In + ":" + (p.In == ParameterLocation.Header ? p.Name.ToLowerInvariant() : p.Name)
            )
            .Select(group =>
            {
                var parameter = group.First();
                parameter.Required = group.Any(p => p.Required);
                return parameter;
            })
            .ToList();

    private static void AddRequestExample(OpenApiOperation operation, Endpoint endpoint)
    {
        if (
            operation.RequestBody?.Content.TryGetValue("application/json", out var body) == true
            && endpoint.Is("WorkRequests", "Create")
        )
            body.Example = new OpenApiObject
            {
                ["title"] = new OpenApiString("Update the public contract"),
                ["description"] = new OpenApiString(
                    "Implement the requested change and verify it."
                ),
                ["mode"] = new OpenApiString("implement"),
            };
    }

    private static string ExampleCode(int status) =>
        status switch
        {
            400 => ErrorCodes.ValidationFailed,
            401 => ErrorCodes.AuthenticationRequired,
            403 => ErrorCodes.Forbidden,
            404 => ErrorCodes.NotFound,
            405 => ErrorCodes.MethodNotAllowed,
            409 => ErrorCodes.Conflict,
            413 => ErrorCodes.PayloadTooLarge,
            415 => ErrorCodes.UnsupportedMediaType,
            422 => ErrorCodes.Unprocessable,
            429 => ErrorCodes.RateLimited,
            503 => ErrorCodes.Unavailable,
            _ => ErrorCodes.InternalError,
        };

    private static string ErrorDescription(int status) =>
        status switch
        {
            400 => "Invalid request or cursor.",
            401 => "Authentication required.",
            403 => "Insufficient scope or project role.",
            404 => "Resource not found or not visible in this tenant.",
            409 => "State, version or idempotency conflict.",
            422 => "Request cannot be processed.",
            429 => "Rate or quota limit exceeded.",
            >= 500 => "Internal failure; use traceId for support.",
            _ => "Request rejected.",
        };
}
