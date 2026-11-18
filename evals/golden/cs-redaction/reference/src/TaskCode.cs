using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

public static class TaskCode
{
    public static Dictionary<string, string> Redact(IReadOnlyDictionary<string, string> fields)
    {
        var secrets = new HashSet<string>(
            new[] { "password", "token", "apiKey" },
            StringComparer.OrdinalIgnoreCase
        );
        return fields.ToDictionary(
            x => x.Key,
            x => secrets.Contains(x.Key) ? "[REDACTED]" : x.Value
        );
    }
}
