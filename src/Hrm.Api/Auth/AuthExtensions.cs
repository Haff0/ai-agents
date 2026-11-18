using Microsoft.AspNetCore.Authentication;
using Microsoft.OpenApi.Models;

namespace Hrm.Api.Auth;

public static class AuthExtensions
{
    public static IServiceCollection AddApiKeyAuth(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        services.Configure<ApiKeyOptions>(configuration.GetSection(ApiKeyOptions.SectionName));
        var policyScheme = configuration.GetValue<bool>($"{OidcOptions.SectionName}:Enabled")
            ? OidcOptions.SelectorScheme
            : ApiKeyAuthenticationHandler.SchemeName;

        services
            .AddAuthentication(ApiKeyAuthenticationHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(
                ApiKeyAuthenticationHandler.SchemeName,
                null
            );

        services.AddAuthorization(options =>
        {
            foreach (
                var scope in new[]
                {
                    Scopes.WorkWrite,
                    Scopes.WorkRead,
                    Scopes.WorkApprove,
                    Scopes.SearchRead,
                    Scopes.ProjectRead,
                    Scopes.ProjectWrite,
                    Scopes.NotificationRead,
                    Scopes.NotificationWrite,
                    Scopes.Admin,
                    Scopes.MetricsRead,
                }
            )
            {
                options.AddPolicy(
                    scope,
                    p =>
                        p.AddAuthenticationSchemes(policyScheme)
                            .RequireAuthenticatedUser()
                            .RequireClaim(ApiKeyAuthenticationHandler.ScopeClaim, scope)
                );
            }
        });

        return services;
    }

    public static IServiceCollection AddApiKeySwagger(this IServiceCollection services)
    {
        return services.AddSwaggerGen(c =>
        {
            c.SwaggerDoc(
                "v1",
                new OpenApiInfo
                {
                    Title = "HRM API",
                    Version = "v1",
                    Description =
                        "Stable HTTP API. See documentation/api/api-contract.md for errors, cursor pagination and legacy deprecation.",
                }
            );
            c.DocInclusionPredicate(
                (name, api) =>
                    name == "v1"
                    && (
                        api.RelativePath == "api/v1"
                        || api.RelativePath?.StartsWith("api/v1/", StringComparison.Ordinal) == true
                    )
            );
            c.SupportNonNullableReferenceTypes();
            c.CustomSchemaIds(t =>
                t.IsGenericType
                    ? t.Name.Split('`')[0]
                        + "Of"
                        + string.Join("And", t.GetGenericArguments().Select(a => a.Name))
                    : t.FullName!.Replace('+', '.')
            );
            c.OperationFilter<Hrm.Api.Contract.ContractOperationFilter>();
            c.DocumentFilter<Hrm.Api.Contract.ContractDocumentFilter>();
            c.SchemaFilter<Hrm.Api.Contract.ContractSchemaFilter>();
            var xml = Path.ChangeExtension(typeof(AuthExtensions).Assembly.Location, ".xml");
            if (File.Exists(xml))
                c.IncludeXmlComments(xml);
            AddSecurityDefinitions(c);
        });
    }

    /// <summary>Ba kiểu xác thực: chữ ký webhook GitHub/Jira và API key mặc định (áp cho mọi operation không ghi đè).</summary>
    private static void AddSecurityDefinitions(
        Swashbuckle.AspNetCore.SwaggerGen.SwaggerGenOptions c
    )
    {
        c.AddSecurityDefinition(
            "WebhookSignature",
            new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Header,
                Name = "X-Hub-Signature-256",
                Description =
                    "Configured issue webhook signature. GitHub uses X-Hub-Signature-256; Jira uses X-Hub-Signature. Never use the normal API key as a webhook secret.",
            }
        );
        c.AddSecurityDefinition(
            "JiraWebhookSignature",
            new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Header,
                Name = "X-Hub-Signature",
                Description = "Configured Jira issue webhook HMAC signature.",
            }
        );
        c.AddSecurityDefinition(
            ApiKeyAuthenticationHandler.SchemeName,
            new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Header,
                Name = ApiKeyAuthenticationHandler.HeaderName,
            }
        );
        c.AddSecurityRequirement(
            new OpenApiSecurityRequirement
            {
                [
                    new OpenApiSecurityScheme
                    {
                        Reference = new OpenApiReference
                        {
                            Type = ReferenceType.SecurityScheme,
                            Id = ApiKeyAuthenticationHandler.SchemeName,
                        },
                    }
                ] = Array.Empty<string>(),
            }
        );
    }
}
