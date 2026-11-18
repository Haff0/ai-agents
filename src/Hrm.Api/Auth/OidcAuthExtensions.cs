using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Hrm.Api.Auth;

/// <summary>Đăng ký JWT validation và ánh xạ tường minh sang danh tính/tenant/scope nội bộ.</summary>
public static class OidcAuthExtensions
{
    public static IServiceCollection AddOidcAuth(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        var section = configuration.GetSection(OidcOptions.SectionName);
        services.AddOptions<OidcOptions>().Bind(section).ValidateOnStart();
        services.AddSingleton<IValidateOptions<OidcOptions>, OidcOptionsValidator>();
        services.TryAddSingleton<BearerRequestClassifier>();

        if (!section.GetValue<bool>(nameof(OidcOptions.Enabled)))
            return services;

        // Không chuyển validation exception/token tới provider logger, kể cả provider ngoài formatter của repo.
        services.AddLogging(logging =>
            logging.AddFilter("Microsoft.AspNetCore.Authentication.JwtBearer", LogLevel.None)
        );

        services.AddSingleton<OidcClaimMapper>();
        services.AddHostedService<OidcScopeMappingWarnings>();

        services
            .AddAuthentication(options =>
            {
                options.DefaultScheme = OidcOptions.SelectorScheme;
                options.DefaultAuthenticateScheme = OidcOptions.SelectorScheme;
                options.DefaultChallengeScheme = OidcOptions.SelectorScheme;
                options.DefaultForbidScheme = OidcOptions.SelectorScheme;
            })
            .AddPolicyScheme(
                OidcOptions.SelectorScheme,
                null,
                options => options.ForwardDefaultSelector = SelectScheme
            )
            .AddJwtBearer(JwtBearerDefaults.AuthenticationScheme, _ => { });

        services
            .AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<OidcOptions>, IHostEnvironment>(
                (jwt, oidc, environment) =>
                    // Value được validate trước khi lấy provider; không dùng cấu hình sai để gọi metadata.
                    ConfigureJwt(jwt, oidc.Value.Providers.Single(), environment)
            );

        return services;
    }

    private static void ConfigureJwt(
        JwtBearerOptions jwt,
        OidcProviderOptions provider,
        IHostEnvironment environment
    )
    {
        jwt.Authority = provider.Authority;
        jwt.Audience = provider.Audience;
        jwt.RequireHttpsMetadata = !(
            environment.IsDevelopment() && new Uri(provider.Authority).Scheme == Uri.UriSchemeHttp
        );
        jwt.MapInboundClaims = false;
        jwt.SaveToken = false;
        jwt.IncludeErrorDetails = false;
        jwt.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            RequireSignedTokens = true,
            RequireExpirationTime = true,
            ValidAlgorithms = provider.AllowedAlgorithms.ToArray(),
            ClockSkew = TimeSpan.FromSeconds(provider.ClockSkewSeconds),
        };
        jwt.Events = new JwtBearerEvents
        {
            OnMessageReceived = ReceiveBearer,
            OnTokenValidated = context =>
            {
                context.Principal = context
                    .HttpContext.RequestServices.GetRequiredService<OidcClaimMapper>()
                    .Map(context.Principal, provider, context.Scheme.Name);
                return Task.CompletedTask;
            },
            OnChallenge = ChallengeBearer,
        };
    }

    private static Task ReceiveBearer(MessageReceivedContext context)
    {
        var credential = BearerRequestClassifier.ParseHeader(context.Request);
        if (credential.Kind == BearerHeaderKind.Malformed)
            context.Fail("Invalid bearer credential.");
        else if (credential.Kind == BearerHeaderKind.Present)
            context.Token = credential.Token;
        else
            context.NoResult();
        return Task.CompletedTask;
    }

    private static async Task ChallengeBearer(JwtBearerChallengeContext context)
    {
        context.HandleResponse();
        var credential = BearerRequestClassifier.ParseHeader(context.Request);
        var invalid =
            context.AuthenticateFailure is not null
            || credential.Kind is BearerHeaderKind.Present or BearerHeaderKind.Malformed;
        context.Response.Headers.WWWAuthenticate = invalid
            ? "Bearer error=\"invalid_token\", error_description=\"The access token is invalid or expired.\""
            : "Bearer";
        await Hrm.Api.Contract.ProblemContract.WriteAsync(
            context.HttpContext,
            StatusCodes.Status401Unauthorized
        );
    }

    private static string SelectScheme(HttpContext context)
    {
        return BearerRequestClassifier.HasBearerHeader(context.Request)
            ? JwtBearerDefaults.AuthenticationScheme
            : ApiKeyAuthenticationHandler.SchemeName;
    }
}
