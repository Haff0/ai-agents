using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

public static class TaskCode
{
    private static string Normalize(string? value) => value?.Trim() ?? "";

    public static string ForDisplay(string? value) => Normalize(value);

    public static string ForSearch(string? value) => Normalize(value);
}
