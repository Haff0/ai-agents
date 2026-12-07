using System.Text;
using System.Text.Json;

namespace RunsReader;

internal sealed record JsonlReadResult(IReadOnlyList<JsonElement> Items, bool HasMore, long NextOffset, bool Reset);
internal sealed record LiveReadResult(string Content, long NextOffset, bool Reset, bool Exists);
internal sealed record ByteLines(string[] Lines, long NextOffset, long Length, bool Reset);

internal static class IncrementalTailReader
{
    private const int SmallFileLimit = 256 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, false);

    internal static JsonlReadResult Jsonl(string path, int limit, string? before, long? afterOffset)
    {
        limit = Math.Clamp(limit, 1, 1000);
        if (!File.Exists(path)) return new([], false, 0, afterOffset is > 0);
        using var stream = Open(path);
        if (afterOffset is >= 0)
        {
            if (afterOffset.Value > stream.Length) return Tail(stream, limit, before, true);
            return Increment(stream, afterOffset.Value, limit, before);
        }
        return before is null or "" ? Tail(stream, limit, null, false) : FromStart(stream, limit, before);
    }

    internal static LiveReadResult Live(string path, int tailChars, long? offset)
    {
        if (!File.Exists(path)) return new("", 0, offset is > 0, false);
        using var stream = Open(path);
        var length = stream.Length;
        if (offset.HasValue && offset.Value > length) return TailLive(stream, tailChars, true);
        if (offset.HasValue && offset.Value == length) return new("", length, false, true);
        var start = offset ?? Math.Max(0, length - Math.Clamp(tailChars, 1, 60000));
        stream.Seek(start, SeekOrigin.Begin);
        var bytes = new byte[Math.Min(Math.Clamp(tailChars, 1, 60000), checked((int)Math.Min(int.MaxValue, length - start)))];
        var read = stream.Read(bytes, 0, bytes.Length);
        if (read == 0) return new("", start, false, true);
        var validStart = Utf8Start(bytes.AsSpan(0, read));
        var valid = Utf8Length(bytes, read);
        return new(Utf8.GetString(bytes, validStart, valid - validStart), offset.HasValue ? start + valid : length, false, true);
    }

    internal static ByteLines ReadLines(string path, long offset)
    {
        if (!File.Exists(path)) return new([], 0, 0, offset > 0);
        using var stream = Open(path);
        var length = stream.Length;
        if (length < offset) offset = 0;
        stream.Seek(offset, SeekOrigin.Begin);
        var bytes = ReadToEnd(stream, length - offset);
        var lastNewline = Array.LastIndexOf(bytes, (byte)'\n');
        if (lastNewline < 0) return new([], offset, length, false);
        var complete = Utf8.GetString(bytes, 0, lastNewline + 1).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return new(complete, offset + lastNewline + 1, length, false);
    }

    private static JsonlReadResult Increment(FileStream stream, long offset, int limit, string? before)
    {
        stream.Seek(offset, SeekOrigin.Begin);
        var bytes = ReadToEnd(stream, stream.Length - offset);
        var lastNewline = Array.LastIndexOf(bytes, (byte)'\n');
        if (lastNewline < 0) return new([], false, offset, false);
        var lines = Utf8.GetString(bytes, 0, lastNewline + 1).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var valid = Parse(lines);
        if (!string.IsNullOrWhiteSpace(before)) valid = valid.Where(item => !item.TryGetProperty("ts", out var ts) || string.CompareOrdinal(ts.GetString(), before) < 0).ToArray();
        return new(valid.TakeLast(limit).ToArray(), valid.Length > limit, offset + lastNewline + 1, false);
    }

    private static JsonlReadResult Tail(FileStream stream, int limit, string? before, bool reset)
    {
        var lines = ReadTailLines(stream, limit + 2, out var next);
        var items = Parse(lines);
        if (before is not null) items = items.Where(item => !item.TryGetProperty("ts", out var ts) || string.CompareOrdinal(ts.GetString(), before) < 0).ToArray();
        return new(items.TakeLast(limit).ToArray(), items.Length > limit, next, reset);
    }

    private static JsonlReadResult FromStart(FileStream stream, int limit, string before)
    {
        stream.Seek(0, SeekOrigin.Begin);
        var bytes = ReadToEnd(stream, stream.Length);
        var lastNewline = Array.LastIndexOf(bytes, (byte)'\n');
        var lines = lastNewline < 0 ? [] : Utf8.GetString(bytes, 0, lastNewline + 1).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var items = Parse(lines).Where(item => !item.TryGetProperty("ts", out var ts) || string.CompareOrdinal(ts.GetString(), before) < 0).ToArray();
        return new(items.TakeLast(limit).ToArray(), items.Length > limit, lastNewline + 1L, false);
    }

    private static string[] ReadTailLines(FileStream stream, int count, out long nextOffset)
    {
        var length = stream.Length;
        var window = Math.Min(length, SmallFileLimit);
        long start;
        byte[] bytes;
        int lastComplete;
        do
        {
            start = Math.Max(0, length - window);
            stream.Seek(start, SeekOrigin.Begin);
            bytes = ReadToEnd(stream, length - start);
            lastComplete = Array.LastIndexOf(bytes, (byte)'\n');
            var completeLines = CountNewlines(bytes, lastComplete + 1);
            if (start == 0 || completeLines > count) break;
            window = Math.Min(length, window * 2);
        } while (true);
        if (lastComplete < 0) { nextOffset = start; return []; }
        var completeBytes = bytes.AsSpan(0, lastComplete + 1).ToArray();
        var allLines = Utf8.GetString(completeBytes).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (start > 0 && allLines.Length > 0) allLines = allLines[1..];
        var chosen = allLines.TakeLast(count).ToArray();
        nextOffset = start + lastComplete + 1L;
        return chosen;
    }

    private static int CountNewlines(byte[] bytes, int length) { var count = 0; for (var i = 0; i < length; i++) if (bytes[i] == (byte)'\n') count++; return count; }

    private static JsonElement[] Parse(IEnumerable<string> lines) => lines.Select(line => ParseLine(line)).Where(item => item.HasValue).Select(item => item!.Value).ToArray();
    private static JsonElement? ParseLine(string line) { try { return JsonDocument.Parse(line.Trim()).RootElement.Clone(); } catch (JsonException) { return null; } }
    private static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    private static byte[] ReadToEnd(Stream stream, long count) { using var memory = new MemoryStream(); var buffer = new byte[81920]; while (count > 0) { var read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, count)); if (read == 0) break; memory.Write(buffer, 0, read); count -= read; } return memory.ToArray(); }
    private static LiveReadResult TailLive(FileStream stream, int max, bool reset) { var length = stream.Length; var start = Math.Max(0, length - Math.Clamp(max, 1, 60000)); stream.Seek(start, SeekOrigin.Begin); var bytes = ReadToEnd(stream, length - start); var validStart = Utf8Start(bytes); return new(Utf8.GetString(bytes, validStart, bytes.Length - validStart), length, reset, true); }
    private static int Utf8Start(byte[] bytes) => Utf8Start(bytes.AsSpan());
    private static int Utf8Start(ReadOnlySpan<byte> bytes) { var start = 0; while (start < bytes.Length && (bytes[start] & 0xC0) == 0x80) start++; return start; }
    private static int Utf8Length(byte[] bytes, int length) { var lead = length - 1; while (lead >= 0 && (bytes[lead] & 0xC0) == 0x80) lead--; if (lead < 0) return 0; var first = bytes[lead]; var needed = first < 0x80 ? 1 : first < 0xE0 ? 2 : first < 0xF0 ? 3 : 4; return length - lead < needed ? lead : length; }
}
