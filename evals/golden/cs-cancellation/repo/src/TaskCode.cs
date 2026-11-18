using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

public static class TaskCode
{
    public static async Task<int> RunAsync(CancellationToken ct)
    {
        await Task.Delay(5);
        return 42;
    }
}
