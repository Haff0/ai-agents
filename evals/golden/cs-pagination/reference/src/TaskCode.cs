using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

public static class TaskCode
{
    public static int[] Page(int[] values, int page, int size)
    {
        if (page < 1 || size < 1)
            throw new ArgumentOutOfRangeException();
        long offset = ((long)page - 1) * size;
        return offset >= values.Length
            ? Array.Empty<int>()
            : values.Skip((int)offset).Take(size).ToArray();
    }
}
