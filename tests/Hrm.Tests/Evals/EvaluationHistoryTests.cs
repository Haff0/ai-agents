using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Evaluation;
using Hrm.Infrastructure.Evaluation;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Tests.Evals;

public sealed class EvaluationHistoryTests
{
    [Fact]
    public async Task History_updates_one_experiment_and_is_filtered_by_tenant()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var id = Guid.NewGuid();
        var tenant = new AmbientTenantContext();
        tenant.SetTenant(a);
        await using var db = new AppDbContext(options, tenant);
        var store = new EfEvaluationHistoryStore(db);
        await store.SaveAsync(id, a, false, "running", "{}", default);
        await store.SaveAsync(id, a, false, "completed", "{\"score\":100}", default);
        var item = await db.EvaluationExperiments.SingleAsync();
        Assert.Equal("completed", item.State);
        Assert.Equal("{\"score\":100}", item.ReportJson);
        tenant.SetTenant(b);
        Assert.Empty(await db.EvaluationExperiments.ToListAsync());
        db.EvaluationExperiments.Add(EvaluationExperiment.Create(Guid.NewGuid(), a, false));
        await Assert.ThrowsAsync<TenantIsolationException>(() => db.SaveChangesAsync());
    }
}
