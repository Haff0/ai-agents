using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Audit;
using Hrm.Infrastructure.Audit;
using Hrm.Infrastructure.Persistence;
using Hrm.Tests.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Tests.Audit;

/// <summary>
/// Giàn test cho nhật ký audit (plan 025): DB in-memory dùng chung + DI tối thiểu (tenant theo phạm vi, EfAuditLog) để dựng
/// "nhiều request/tiến trình" bằng nhiều phạm vi DI độc lập mà không cần khởi động host API.
/// </summary>
internal sealed class AuditRig : IAsyncDisposable
{
    public static readonly Guid TenantA = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    public static readonly Guid TenantB = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000001");

    public string DbName { get; } = Guid.NewGuid().ToString();
    public ManualTimeProvider Time { get; } = new();
    public DateTime StartUtc => new(2026, 10, 10, 0, 0, 0, DateTimeKind.Utc); // mốc đầu của ManualTimeProvider
    public ServiceProvider Services { get; }

    public AuditRig(Dictionary<string, string?>? config = null)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(config ?? new())
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(Time);
        services.AddDbContext<AppDbContext>(o =>
            o.UseInMemoryDatabase(DbName).AddInterceptors(new AuditTestSequenceInterceptor())
        );
        services.AddScoped<AmbientTenantContext>();
        services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<AmbientTenantContext>());
        services.AddScoped<ITenantContextAccessor>(sp =>
            sp.GetRequiredService<AmbientTenantContext>()
        );
        services.AddAuditLog(configuration);
        Services = services.BuildServiceProvider();
    }

    /// <summary>Phạm vi DI như một request: tenant/chủ thể cho trước, hoặc ngữ cảnh hệ thống, hoặc chưa xác thực (cả hai bỏ trống).</summary>
    public IServiceScope Scope(Guid? tenant = null, string? subject = null, bool system = false)
    {
        var scope = Services.CreateScope();
        var accessor = scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>();
        if (system)
            accessor.SetSystem();
        else if (tenant is { } t)
            accessor.SetTenant(t, subject);
        return scope;
    }

    /// <summary>Đọc toàn bộ bảng audit (mọi tenant) theo thứ tự thêm vào.</summary>
    public async Task<List<AuditEntry>> ReadAsync(
        Func<IQueryable<AuditEntry>, IQueryable<AuditEntry>>? filter = null
    )
    {
        using var scope = Scope(system: true);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        IQueryable<AuditEntry> rows = db.AuditEntries.AsNoTracking();
        if (filter is not null)
            rows = filter(rows);
        return await rows.OrderBy(x => x.Sequence).ToListAsync();
    }

    public ValueTask DisposeAsync() => Services.DisposeAsync();
}

/// <summary>EF InMemory không thực thi identity-by-default của PostgreSQL; mô phỏng chỉ cho test.</summary>
internal sealed class AuditTestSequenceInterceptor : SaveChangesInterceptor
{
    private static long _sequence;

    private static void Assign(DbContext? context)
    {
        if (context is null)
            return;
        foreach (
            var entry in context
                .ChangeTracker.Entries<AuditEntry>()
                .Where(x => x.State == EntityState.Added && x.Entity.Sequence == 0)
        )
            entry.Property(nameof(AuditEntry.Sequence)).CurrentValue = Interlocked.Increment(
                ref _sequence
            );
    }

    public override InterceptionResult<int> SavingChanges(
        DbContextEventData eventData,
        InterceptionResult<int> result
    )
    {
        Assign(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default
    )
    {
        Assign(eventData.Context);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }
}
