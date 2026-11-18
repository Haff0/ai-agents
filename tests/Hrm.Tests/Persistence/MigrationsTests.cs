using System.Text.RegularExpressions;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Hrm.Tests.Persistence;

/// <summary>
/// Kiểm tra chuỗi migration EF mà KHÔNG cần Postgres (provider Npgsql chỉ dựng model/sinh SQL, không mở kết nối).
/// Phần áp lên Postgres thật nằm ở <c>Integration/MigrationsPostgresTests</c>.
/// </summary>
public class MigrationsTests
{
    private static AppDbContext NewDb() => AppDbContextFactory.Create(null);

    /// <summary>Tương đương <c>dotnet ef migrations has-pending-model-changes</c> (EF 8 chưa có API công khai để gọi trực tiếp).</summary>
    private static bool HasPendingModelChanges(AppDbContext db)
    {
        var differ = db.GetService<IMigrationsModelDiffer>();
        var initializer = db.GetService<IModelRuntimeInitializer>();
        var designTimeModel = db.GetService<IDesignTimeModel>().Model;

        var snapshotModel = db.GetService<IMigrationsAssembly>().ModelSnapshot?.Model;
        if (snapshotModel is IMutableModel mutable)
            snapshotModel = mutable.FinalizeModel();
        if (snapshotModel is not null)
            snapshotModel = initializer.Initialize(snapshotModel);

        return differ.HasDifferences(
            snapshotModel?.GetRelationalModel(),
            designTimeModel.GetRelationalModel()
        );
    }

    [Fact]
    public void Model_hien_tai_khong_lech_snapshot_migration()
    {
        using var db = NewDb();
        Assert.False(
            HasPendingModelChanges(db),
            "Model EF khác ảnh chụp migration: thêm migration mới bằng `dotnet ef migrations add <Ten> --project src/Hrm.Infrastructure --output-dir Persistence/Migrations` (xem README, mục Quản lý schema DB)."
        );
    }

    [Fact]
    public void Phep_so_sanh_phat_hien_lech_khi_snapshot_rong()
    {
        // Đối chứng để test "không lệch" ở trên không rỗng nghĩa: so với model rỗng thì phải thấy khác biệt.
        using var db = NewDb();
        var differ = db.GetService<IMigrationsModelDiffer>();
        var current = db.GetService<IDesignTimeModel>().Model.GetRelationalModel();
        Assert.True(differ.HasDifferences(null, current));
    }

    [Fact]
    public void Snapshot_chua_du_cac_thuc_the_cua_AppDbContext()
    {
        using var db = NewDb();
        var snapshot = db.GetService<IMigrationsAssembly>().ModelSnapshot;
        Assert.NotNull(snapshot);

        // Entity trong snapshot không có kiểu CLR (kiểu Dictionary) nên so theo tên đầy đủ.
        var names = snapshot!.Model.GetEntityTypes().Select(e => e.Name).ToHashSet();
        foreach (var expected in db.Model.GetEntityTypes().Select(e => e.Name))
            Assert.Contains(expected, names);
        Assert.Contains("Hrm.Domain.Tasks.WorkRequest", names);
        Assert.Contains("Hrm.Domain.Tasks.AgentRun", names);
    }

    [Fact]
    public void Co_migration_baseline_va_ten_theo_quy_uoc()
    {
        using var db = NewDb();
        var ids = db.Database.GetMigrations().ToList();

        Assert.NotEmpty(ids);
        Assert.Contains(ids, id => id.EndsWith("_InitialCreate", StringComparison.Ordinal));

        // Id = <yyyyMMddHHmmss>_<TenPascalCase> (EF tự gắn mốc thời gian nên thứ tự áp dụng = thứ tự thời gian).
        var pattern = new Regex(@"^\d{14}_[A-Z][A-Za-z0-9]*$");
        foreach (var id in ids)
            Assert.Matches(pattern, id);

        Assert.Equal(ids.OrderBy(i => i, StringComparer.Ordinal), ids);
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    [Fact]
    public void Moi_migration_co_Down_de_rollback()
    {
        // Rollback bằng `database update <MigrationTruoc>` cần Down thực sự; Down rỗng sẽ âm thầm không hoàn tác gì.
        using var db = NewDb();
        var assembly = db.GetService<IMigrationsAssembly>();
        foreach (var info in assembly.Migrations.Values)
        {
            var migration = assembly.CreateMigration(info, db.Database.ProviderName!);
            Assert.NotEmpty(migration.DownOperations);
            Assert.NotEmpty(migration.UpOperations);
        }
    }

    [Fact]
    public void Script_idempotent_tu_dau_den_cuoi_tao_du_bang_va_index()
    {
        using var db = NewDb();
        var script = db.GetService<IMigrator>()
            .GenerateScript(options: MigrationsSqlGenerationOptions.Idempotent);

        Assert.Contains("__EFMigrationsHistory", script);
        Assert.Contains("CREATE TABLE \"WorkRequests\"", script);
        Assert.Contains("CREATE TABLE \"AgentRuns\"", script);
        Assert.Contains("CREATE TABLE \"Employees\"", script);
        Assert.Contains("CREATE UNIQUE INDEX \"IX_WorkRequests_IdempotencyKey\"", script);
        Assert.Contains("CREATE INDEX \"IX_WorkRequests_Status_CreatedUtc\"", script);
        Assert.Contains("CREATE INDEX \"IX_AgentRuns_WorkRequestId\"", script);
        // Idempotent: bọc trong khối kiểm tra lịch sử migration để chạy lại không lỗi.
        Assert.Contains("IF NOT EXISTS(SELECT 1 FROM \"__EFMigrationsHistory\"", script);
    }

    [Fact]
    public void Factory_dung_chuoi_ket_noi_duoc_cap_va_roi_ve_chuoi_offline_khi_thieu()
    {
        using var given = AppDbContextFactory.Create("Host=db.internal;Database=hrm;Username=u");
        Assert.Contains("db.internal", given.Database.GetConnectionString());

        foreach (var missing in new string?[] { null, "", "   " })
        {
            using var fallback = AppDbContextFactory.Create(missing);
            Assert.Equal(
                AppDbContextFactory.OfflinePlaceholderConnectionString,
                fallback.Database.GetConnectionString()
            );
        }
    }

    [Fact]
    public void Factory_design_time_tao_duoc_context_khong_can_host()
    {
        using var db = new AppDbContextFactory().CreateDbContext([]);
        Assert.True(db.Database.IsNpgsql());
    }
}
