using Hrm.Domain.Diagnostics;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Persistence.Rls;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Hrm.Tests.Diagnostics;

public sealed class DiagnosticsSchemaTests
{
    [Fact]
    public void PostgreSQL_schema_retains_cleanup_index_has_unique_identity_and_applies_RLS()
    {
        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql("Host=unused;Database=unused").Options);
        var artifact = db.Model.FindEntityType(typeof(RunArtifact))!;
        Assert.NotNull(artifact.GetQueryFilter()); Assert.Empty(artifact.GetForeignKeys());
        Assert.Contains(artifact.GetIndexes(), i => i.IsUnique && i.Properties.Select(p => p.Name).SequenceEqual(new[] { "TenantId", "RunId", "Name" }));
        Assert.Contains(RowLevelSecuritySql.Tables, t => t.Table == "RunArtifacts");
        var sql = db.GetService<IMigrator>().GenerateScript("20261015091251_AddIssueIntake", "20261016173027_AddRunArtifacts", MigrationsSqlGenerationOptions.Idempotent);
        Assert.Contains("CREATE TABLE \"RunArtifacts\"", sql); Assert.Contains("FORCE ROW LEVEL SECURITY", sql);
        Assert.Contains("NULLIF(current_setting('app.tenant_id', true), '')::uuid", sql);
        Assert.DoesNotContain("ON DELETE CASCADE", sql);
    }
    [Theory]
    [InlineData("validation-0.json")]
    [InlineData("../result.json")]
    [InlineData("stdout.log/extra")]
    public void Domain_index_rejects_unbounded_artifact_names(string name)
        => Assert.Throws<ArgumentException>(() => RunArtifact.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), name, DateTime.UtcNow));
}
