using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

public static class TaskCode
{
    public static bool Reserve(decimal spent, decimal reserved, decimal next, decimal limit) =>
        spent + next <= limit;
}
