using System.Data.Common;
using Hrm.Application.Abstractions.Tenancy;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Persistence.Rls;

/// <summary>
/// Mỗi lần mở kết nối Postgres (kể cả kết nối lấy từ pool) đặt biến phiên <c>app.tenant_id</c>/<c>app.bypass_rls</c> theo
/// <see cref="ITenantContext"/> của scope hiện tại để policy RLS dùng. Tắt bằng <c>Tenancy:RowLevelSecurity:Enabled=false</c>.
/// Đặt lại ở MỖI lần mở nên giá trị của lần dùng trước (pool) không bao giờ rò sang request khác.
/// </summary>
public sealed class TenantSessionInterceptor : DbConnectionInterceptor
{
    public const string Sql =
        "SELECT set_config('"
        + RowLevelSecuritySql.TenantSetting
        + "', @hrm_tenant, false), "
        + "set_config('"
        + RowLevelSecuritySql.BypassSetting
        + "', @hrm_bypass, false)";

    private readonly ITenantContext _tenant;
    private readonly IOptions<TenancyOptions> _options;

    public TenantSessionInterceptor(ITenantContext tenant, IOptions<TenancyOptions> options)
    {
        _tenant = tenant;
        _options = options;
    }

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        if (!_options.Value.RowLevelSecurity.Enabled)
            return;
        using var cmd = Build(connection);
        cmd.ExecuteNonQuery();
    }

    public override async Task ConnectionOpenedAsync(
        DbConnection connection,
        ConnectionEndEventData eventData,
        CancellationToken cancellationToken = default
    )
    {
        if (!_options.Value.RowLevelSecurity.Enabled)
            return;
        await using var cmd = Build(connection);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Giá trị phiên cho một context: tenant (rỗng nếu chưa có) và cờ bypass (chỉ ngữ cảnh hệ thống).</summary>
    public static (string Tenant, string Bypass) SessionValues(ITenantContext tenant) =>
        (tenant.TenantId?.ToString("D") ?? string.Empty, tenant.IsSystem ? "on" : "off");

    private DbCommand Build(DbConnection connection)
    {
        var (tenant, bypass) = SessionValues(_tenant);
        var cmd = connection.CreateCommand();
        cmd.CommandText = Sql;
        Add(cmd, "hrm_tenant", tenant);
        Add(cmd, "hrm_bypass", bypass);
        return cmd;
    }

    private static void Add(DbCommand cmd, string name, string value)
    {
        var p = cmd.CreateParameter();
        p.ParameterName = name;
        p.Value = value;
        cmd.Parameters.Add(p);
    }
}
