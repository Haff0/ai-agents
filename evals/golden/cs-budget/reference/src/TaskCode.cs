using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

public static class TaskCode
{
    public static bool Reserve(decimal spent, decimal reserved, decimal next, decimal limit)
    {
        if (spent < 0 || reserved < 0 || next < 0 || limit < 0)
            throw new ArgumentOutOfRangeException();
        if (spent > limit || reserved > limit - spent)
            return false;
        return next <= limit - spent - reserved;
    }
}
