namespace RunsReader;

// Keeps the most recent bytes of terminal output so a reconnecting browser can be shown what it missed. Not thread safe; callers lock.
public sealed class PtyRingBuffer(int capacity)
{
    private readonly byte[] data = new byte[capacity];
    private int start;
    private int count;

    public int Count => count;

    public void Append(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= capacity)
        {
            bytes[^capacity..].CopyTo(data);
            start = 0;
            count = capacity;
            return;
        }
        var end = (start + count) % capacity;
        var first = Math.Min(bytes.Length, capacity - end);
        bytes[..first].CopyTo(data.AsSpan(end));
        bytes[first..].CopyTo(data);
        var total = count + bytes.Length;
        if (total > capacity)
        {
            start = (start + (total - capacity)) % capacity;
            count = capacity;
        }
        else
            count = total;
    }

    public byte[] ToArray()
    {
        var result = new byte[count];
        var first = Math.Min(count, capacity - start);
        Array.Copy(data, start, result, 0, first);
        Array.Copy(data, 0, result, first, count - first);
        return result;
    }
}
