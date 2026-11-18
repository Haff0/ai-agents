using System.Globalization;
using System.Numerics;
using System.Text;

namespace Hrm.Worker;

/// <summary>
/// Đọc counter từ header AMQP không tin cậy. Không để số âm/tràn số khiến retry lặp vô hạn,
/// và không để bộ đếm defer tràn trở lại số âm sau thời gian chờ dài.
/// </summary>
internal static class MessageHeaderCounter
{
    public static int Read(IDictionary<string, object?>? headers, string name)
    {
        if (headers is null || !headers.TryGetValue(name, out var raw) || raw is null)
            return 0;
        return raw switch
        {
            int i => Math.Max(0, i),
            long l => (int)Math.Clamp(l, 0L, int.MaxValue),
            uint i => (int)Math.Min(i, (uint)int.MaxValue),
            ulong l => (int)Math.Min(l, (ulong)int.MaxValue),
            short s => Math.Max(0, (int)s),
            byte b => b,
            byte[] b => Parse(Encoding.UTF8.GetString(b)),
            ReadOnlyMemory<byte> m => Parse(Encoding.UTF8.GetString(m.Span)),
            string s => Parse(s),
            _ => 0,
        };
    }

    public static int Increment(int count) =>
        count >= int.MaxValue ? int.MaxValue : Math.Max(0, count) + 1;

    private static int Parse(string text)
    {
        if (
            !BigInteger.TryParse(
                text,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var value
            )
        )
            return 0;
        if (value <= 0)
            return 0;
        return value >= int.MaxValue ? int.MaxValue : (int)value;
    }
}
