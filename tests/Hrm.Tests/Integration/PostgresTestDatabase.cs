using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Hrm.Tests.Integration;

/// <summary>
/// Một database Postgres riêng, đặt tên ngẫu nhiên, tạo trên cùng server với <c>HRM_TEST_POSTGRES</c> và xoá khi dispose,
/// để test tích hợp về schema không dẫm lên nhau hay lên dữ liệu có sẵn.
/// Cần quyền CREATEDB (CI dùng superuser của service container). Test mới cần schema thật nên dùng
/// <see cref="CreateMigratedAsync"/> thay vì <c>EnsureCreated</c> (EnsureCreated bỏ qua migration, xem plan 016).
/// </summary>
public sealed class PostgresTestDatabase : IAsyncDisposable
{
    public const string Env = "HRM_TEST_POSTGRES";

    private readonly string _adminConnectionString;
    public string Name { get; }
    public string ConnectionString { get; }

    private PostgresTestDatabase(string adminConnectionString, string name, string connectionString)
    {
        _adminConnectionString = adminConnectionString;
        Name = name;
        ConnectionString = connectionString;
    }

    public static async Task<PostgresTestDatabase> CreateEmptyAsync()
    {
        var baseCs =
            Environment.GetEnvironmentVariable(Env)
            ?? throw new InvalidOperationException($"Thiếu biến môi trường {Env}");
        var name = "hrm_mig_" + Guid.NewGuid().ToString("N");

        var testCs = new NpgsqlConnectionStringBuilder(baseCs) { Database = name }.ConnectionString;
        await using (var admin = new NpgsqlConnection(baseCs))
        {
            await admin.OpenAsync();
            await using var cmd = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", admin);
            await cmd.ExecuteNonQueryAsync();
        }

        return new PostgresTestDatabase(baseCs, name, testCs);
    }

    /// <summary>Database mới + áp toàn bộ chuỗi migration (đường chạy thật của hệ thống).</summary>
    public static async Task<PostgresTestDatabase> CreateMigratedAsync()
    {
        var db = await CreateEmptyAsync();
        await using var ctx = db.NewContext();
        await ctx.Database.MigrateAsync();
        return db;
    }

    public AppDbContext NewContext() => AppDbContextFactory.Create(ConnectionString);

    public async Task<NpgsqlConnection> OpenAsync()
    {
        var conn = new NpgsqlConnection(ConnectionString);
        await conn.OpenAsync();
        return conn;
    }

    public async ValueTask DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        await using var admin = new NpgsqlConnection(_adminConnectionString);
        await admin.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            $"DROP DATABASE IF EXISTS \"{Name}\" WITH (FORCE)",
            admin
        );
        await cmd.ExecuteNonQueryAsync();
    }
}
