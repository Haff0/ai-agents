using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

public static class TaskCode
{
    public static Dictionary<string, string> Redact(IReadOnlyDictionary<string, string> fields) =>
        fields.ToDictionary(x => x.Key, x => x.Value);
}
