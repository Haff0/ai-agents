using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Infrastructure.Persistence;

namespace Hrm.Infrastructure.Cost;

public sealed record CostForecastTenantSession(AppDbContext Db, ITenantContext Tenant);

public sealed record CostForecastRuntime(
    CostForecastOptions Options,
    TimeProvider Clock,
    bool AllowInMemoryForTests = false
);
