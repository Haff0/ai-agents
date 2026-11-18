using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

public static class TaskCode
{
    public static int[] Page(int[] values, int page, int size) =>
        values.Skip(page * size).Take(size).ToArray();
}
