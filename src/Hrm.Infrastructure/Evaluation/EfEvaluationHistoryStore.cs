using Hrm.Domain.Evaluation;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Infrastructure.Evaluation;

public sealed class EfEvaluationHistoryStore(AppDbContext db)
{
    public async Task SaveAsync(
        Guid id,
        Guid tenantId,
        bool isFixture,
        string state,
        string reportJson,
        CancellationToken ct
    )
    {
        var item = await db.EvaluationExperiments.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (item is null)
        {
            item = EvaluationExperiment.Create(id, tenantId, isFixture);
            db.EvaluationExperiments.Add(item);
        }
        if (item.TenantId != tenantId || item.IsFixture != isFixture)
            throw new InvalidOperationException("Experiment identity must not change.");
        item.Update(state, reportJson);
        await db.SaveChangesAsync(ct);
    }
}
