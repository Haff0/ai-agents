using System.Globalization;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Retention;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Infrastructure.Cost;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Persistence.Rls;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Worker;

public sealed record CostRollupRebuildRequest(Guid TenantId, DateTime FromUtc, DateTime ToUtc);

/// <summary>Công cụ operator tối thiểu, không tạo normal Host, AI services hoặc Worker loop.</summary>
public static class CostRollupCommand
{
    public static bool IsRequested(string[] args) =>
        args.Length > 0 && string.Equals(args[0], "costs", StringComparison.OrdinalIgnoreCase);

    public static bool TryParse(string[] args, out CostRollupRebuildRequest? request)
    {
        request = null;
        if (
            !IsRequested(args)
            || args.Length != 8
            || !string.Equals(args[1], "rebuild", StringComparison.OrdinalIgnoreCase)
        )
            return false;
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 2; i < args.Length; i += 2)
        {
            if (
                args[i] is not ("--tenant" or "--from" or "--to")
                || !values.TryAdd(args[i], args[i + 1])
            )
                return false;
        }
        if (
            !values.TryGetValue("--tenant", out var tenantText)
            || !Guid.TryParse(tenantText, out var tenantId)
            || tenantId == Guid.Empty
            || !values.TryGetValue("--from", out var fromText)
            || !DateOnly.TryParseExact(
                fromText,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var from
            )
            || !values.TryGetValue("--to", out var toText)
            || !DateOnly.TryParseExact(
                toText,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var to
            )
            || from >= to
            || to.DayNumber - from.DayNumber > CostRollupOptions.AbsoluteMaxRangeDays
        )
            return false;
        request = new(
            tenantId,
            from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
            to.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)
        );
        return true;
    }

    public static async Task<int> RunAsync(string[] args)
    {
        if (!TryParse(args, out var request))
        {
            Console.Error.WriteLine(
                "Usage: costs rebuild --tenant GUID --from yyyy-MM-dd --to yyyy-MM-dd (UTC, exclusive to, max 31 days)."
            );
            return 1;
        }
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, e) =>
        {
            e.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += cancel;
        try
        {
            var configuration = new ConfigurationBuilder()
                .SetBasePath(AppContext.BaseDirectory)
                .AddJsonFile("appsettings.json", optional: true)
                .AddEnvironmentVariables()
                .Build();
            var connection = configuration.GetConnectionString("Default");
            if (string.IsNullOrWhiteSpace(connection))
            {
                Console.Error.WriteLine("cost_rollup.connection_required");
                return 1;
            }
            await using var provider = BuildOperatorServices(configuration, connection)
                .BuildServiceProvider();
            await using var scope = provider.CreateAsyncScope();
            scope
                .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
                .SetTenant(request!.TenantId, "cost-rollup-operator");
            return await ExecuteAsync(
                request,
                scope.ServiceProvider.GetRequiredService<ICostRollupBuilder>(),
                Console.Out,
                cancellation.Token
            );
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            Console.Error.WriteLine(
                "cost_rollup.cancelled: completed days may remain committed; any uncommitted transaction is rolled back."
            );
            return 130;
        }
        catch (Exception)
        {
            Console.Error.WriteLine(
                "cost_rollup.failed: check schema, policy and operator connection configuration."
            );
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= cancel;
        }
    }

    /// <summary>DI tối thiểu cho operator: DbContext có RLS theo tenant hiện hành và bộ dựng rollup; không có AI service hay Worker loop.</summary>
    private static ServiceCollection BuildOperatorServices(
        IConfiguration configuration,
        string connection
    )
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.Configure<RetentionOptions>(
            configuration.GetSection(RetentionOptions.SectionName)
        );
        services.Configure<TenancyOptions>(configuration.GetSection(TenancyOptions.SectionName));
        services.PostConfigure<TenancyOptions>(o =>
        {
            o.RowLevelSecurity.Enabled = true;
            o.RowLevelSecurity.ApplyOnStartup = false;
        });
        services.AddScoped<AmbientTenantContext>();
        services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<AmbientTenantContext>());
        services.AddScoped<ITenantContextAccessor>(sp =>
            sp.GetRequiredService<AmbientTenantContext>()
        );
        services.AddScoped<TenantSessionInterceptor>();
        services.AddDbContext<AppDbContext>(
            (sp, o) =>
                o.UseNpgsql(connection)
                    .AddInterceptors(sp.GetRequiredService<TenantSessionInterceptor>())
        );
        services.AddCostRollups(configuration);
        return services;
    }

    public static async Task<int> ExecuteAsync(
        CostRollupRebuildRequest request,
        ICostRollupBuilder builder,
        TextWriter output,
        CancellationToken ct
    )
    {
        CostRollupRangeResult result;
        try
        {
            result = await builder.RebuildRangeAsync(
                request.TenantId,
                request.FromUtc,
                request.ToUtc,
                ct
            );
            ct.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await output.WriteLineAsync(
                "cost_rollup.cancelled: completed days may remain committed; any uncommitted transaction is rolled back."
            );
            return 130;
        }
        if (
            result.TenantId != request.TenantId
            || result.FromUtc != request.FromUtc
            || result.ToUtc != request.ToUtc
        )
        {
            await output.WriteLineAsync(
                "cost_rollup.invalid_result: result does not cover the requested tenant and range."
            );
            return 2;
        }
        foreach (var day in result.Days)
            await output.WriteLineAsync(
                FormattableString.Invariant(
                    $"{day.DayUtc:yyyy-MM-dd}: {day.Status}, runs={day.SourceRuns}, priced={day.PricedRuns}, knownUsd={day.KnownCostUsd}, rows={day.RowsWritten}, code={day.ErrorCode ?? "none"}"
                )
            );
        await output.WriteLineAsync(
            FormattableString.Invariant(
                $"days: completed={result.CompletedDays}, busy={result.BusyDays}, failed={result.FailedDays}, allSucceeded={result.Succeeded}"
            )
        );
        return result.Succeeded ? 0 : 2;
    }
}
