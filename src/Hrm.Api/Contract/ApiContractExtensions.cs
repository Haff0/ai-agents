using Asp.Versioning;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;

namespace Hrm.Api.Contract;

public static class ApiContractExtensions
{
    public static IServiceCollection AddApiContract(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        services.AddSingleton<IProblemDetailsWriter, ApiProblemWriter>();
        services.AddExceptionHandler<ApiExceptionHandler>();
        services
            .AddApiVersioning(o =>
            {
                o.DefaultApiVersion = new ApiVersion(1, 0);
                o.AssumeDefaultVersionWhenUnspecified = true;
                o.ReportApiVersions = true;
                o.ApiVersionReader = new UrlSegmentApiVersionReader();
            })
            .AddMvc()
            .AddApiExplorer(o =>
            {
                o.GroupNameFormat = "'v'VVV";
                o.SubstituteApiVersionInUrl = true;
            });
        services.Configure<MvcOptions>(o =>
        {
            o.Conventions.Add(new CanonicalV1Convention());
            o.Conventions.Add(new ContractMetadataConvention());
        });
        var protection = services.AddDataProtection().SetApplicationName("Hrm.Api.Cursors.v1");
        if (configuration["ApiContract:CursorKeyRingPath"] is { Length: > 0 } keyRing)
            protection.PersistKeysToFileSystem(new DirectoryInfo(keyRing));
        services.AddScoped<CursorPagination>();
        services.Configure<MvcOptions>(o => o.Filters.Add<CursorCollectionFilter>());
        services.Configure<ProblemDetailsOptions>(o =>
            o.CustomizeProblemDetails = ctx =>
                ProblemContract.Create(
                    ctx.HttpContext,
                    ctx.ProblemDetails.Status ?? ctx.HttpContext.Response.StatusCode,
                    ctx.ProblemDetails
                )
        );
        services.Configure<MvcOptions>(o => o.Filters.Add<ProblemResultFilter>());
        return services;
    }

    public static IApplicationBuilder UseApiContractErrors(this IApplicationBuilder app)
    {
        app.UseExceptionHandler();
        app.UseStatusCodePages(async ctx =>
        {
            if (ctx.HttpContext.Request.Path.StartsWithSegments("/api"))
                await ProblemContract.WriteAsync(
                    ctx.HttpContext,
                    ctx.HttpContext.Response.StatusCode
                );
        });
        return app;
    }
}
