using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Notifications;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Infrastructure.Persistence;

namespace Hrm.Infrastructure.Cost;

public sealed record CostThresholdTenantSession(AppDbContext Db, ITenantContext Tenant);

public sealed record CostThresholdRuntime(
    CostThresholdOptions Options,
    NotificationOptions Notifications,
    TimeProvider Clock,
    bool AllowInMemoryForTests = false
);
