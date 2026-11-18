using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

public static class TaskCode
{
    public static int[] Visible((string Tenant, int Id)[] rows, string? tenant) =>
        string.IsNullOrEmpty(tenant)
            ? Array.Empty<int>()
            : rows.Where(r => string.Equals(r.Tenant, tenant, StringComparison.Ordinal))
                .Select(r => r.Id)
                .ToArray();
}
