using System.Text.Json;

namespace AgentGateway;

public sealed class CircuitEntry
{
    public string Reason { get; set; } = string.Empty;
    public DateTime OpenUntilUtc { get; set; }
}

public sealed class FreeModelEntry
{
    public string Model { get; set; } = string.Empty;
    public DateTime ExpiresUtc { get; set; }
}

/// <summary>Circuit, round-robin, daily call counts and resolved free models, kept between runs because every CLI call is a new process.</summary>
public sealed class GatewayState
{
    public Dictionary<string, CircuitEntry> Circuits { get; set; } = new();
    public Dictionary<string, long> Cursors { get; set; } = new();

    /// <summary>Key is <c>yyyy-MM-dd|connection</c>; keys of other days are dropped when a call is counted.</summary>
    public Dictionary<string, int> DailyCalls { get; set; } = new();

    public Dictionary<string, FreeModelEntry> FreeModels { get; set; } = new();

    public int CallsToday(string connection, DateTime nowUtc) =>
        DailyCalls.GetValueOrDefault(DayKey(connection, nowUtc));

    public void CountCall(string connection, DateTime nowUtc)
    {
        var today = nowUtc.ToString("yyyy-MM-dd") + "|";
        foreach (var stale in DailyCalls.Keys.Where(k => !k.StartsWith(today)).ToList())
            DailyCalls.Remove(stale);
        DailyCalls[DayKey(connection, nowUtc)] = CallsToday(connection, nowUtc) + 1;
    }

    public string? CachedFreeModel(string connection, DateTime nowUtc) =>
        FreeModels.TryGetValue(connection, out var entry) && entry.ExpiresUtc > nowUtc
            ? entry.Model
            : null;

    public void CacheFreeModel(string connection, string model, DateTime expiresUtc) =>
        FreeModels[connection] = new FreeModelEntry { Model = model, ExpiresUtc = expiresUtc };

    private static string DayKey(string connection, DateTime nowUtc) =>
        $"{nowUtc:yyyy-MM-dd}|{connection}";

    public CircuitEntry? OpenCircuit(string connection, DateTime nowUtc) =>
        Circuits.TryGetValue(connection, out var entry) && entry.OpenUntilUtc > nowUtc
            ? entry
            : null;

    public void Open(string connection, string reason, DateTime untilUtc) =>
        Circuits[connection] = new CircuitEntry { Reason = reason, OpenUntilUtc = untilUtc };

    public void Close(string connection) => Circuits.Remove(connection);

    public long AdvanceCursor(string combo)
    {
        var current = Cursors.GetValueOrDefault(combo);
        Cursors[combo] = current + 1;
        return current;
    }

    public long PeekCursor(string combo) => Cursors.GetValueOrDefault(combo);
}

public static class StateStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string DefaultPath(string fileName) =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AgentGateway",
            fileName
        );

    public static GatewayState Load(string path)
    {
        if (!File.Exists(path))
            return new GatewayState();
        try
        {
            return JsonSerializer.Deserialize<GatewayState>(File.ReadAllText(path))
                ?? new GatewayState();
        }
        catch (JsonException)
        {
            return new GatewayState();
        }
    }

    public static void Save(string path, GatewayState state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(state, Json));
        File.Move(temp, path, overwrite: true);
    }
}
