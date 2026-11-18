using System.Collections.Concurrent;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Infrastructure.Repositories;

/// <summary>Bộ nhớ đệm (theo tiến trình) các tenant đã được đảm bảo tồn tại, để không truy vấn DB ở mọi request.</summary>
public sealed class TenantProvisioningCache
{
    private readonly ConcurrentDictionary<Guid, byte> _done = new();

    public bool IsProvisioned(Guid tenantId) => _done.ContainsKey(tenantId);

    public void MarkProvisioned(Guid tenantId) => _done[tenantId] = 0;
}

/// <summary>
/// Tạo tenant và project mặc định của nó khi lần đầu thấy một tenantId hợp lệ (lấy từ cấu hình API key do vận hành kiểm soát).
/// Phải chạy với context đã đặt đúng tenant đó; ID project mặc định tất định nên chạy song song chỉ đụng khoá chính.
/// </summary>
public sealed class TenantProvisioner : ITenantProvisioner
{
    private readonly AppDbContext _db;
    private readonly TenantProvisioningCache _cache;

    public TenantProvisioner(AppDbContext db, TenantProvisioningCache cache)
    {
        _db = db;
        _cache = cache;
    }

    public async Task EnsureAsync(Guid tenantId, CancellationToken ct)
    {
        if (tenantId == Guid.Empty)
            throw new ArgumentException("Tenant id must not be empty.", nameof(tenantId));
        if (_cache.IsProvisioned(tenantId))
            return;

        var projectId = DefaultIds.ProjectIdFor(tenantId);
        var tenantExists = await _db.Tenants.AnyAsync(x => x.Id == tenantId, ct);
        var projectExists = await _db.Projects.AnyAsync(x => x.Id == projectId, ct);

        if (!tenantExists || !projectExists)
        {
            if (!tenantExists)
                _db.Tenants.Add(
                    Tenant.Create(
                        tenantId,
                        tenantId == DefaultIds.TenantId
                            ? DefaultIds.TenantName
                            : "Tenant " + tenantId.ToString("N")[..8]
                    )
                );
            if (!projectExists)
                _db.Projects.Add(
                    Project.Create(projectId, tenantId, DefaultIds.ProjectName, isDefault: true)
                );

            try
            {
                await _db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                // Tiến trình khác vừa tạo trước: chấp nhận nếu bản ghi đã có, ngược lại là lỗi thật.
                _db.ChangeTracker.Clear();
                var ok =
                    await _db.Tenants.AnyAsync(x => x.Id == tenantId, ct)
                    && await _db.Projects.AnyAsync(x => x.Id == projectId, ct);
                if (!ok)
                    throw;
            }
        }

        _cache.MarkProvisioned(tenantId);
    }
}
