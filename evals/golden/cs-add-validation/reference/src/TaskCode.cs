using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

public static class TaskCode
{
    public static string[] Validate(string? title, int priority)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(title) || title.Trim().Length > 80)
            errors.Add("title");
        if (priority < 1 || priority > 5)
            errors.Add("priority");
        return errors.ToArray();
    }
}
