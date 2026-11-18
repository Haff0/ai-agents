using System.Text;

namespace Hrm.Cli.Output;

/// <summary>Bảng văn bản căn cột đơn giản (ASCII, không màu) để dễ pipe/grep.</summary>
public static class TableWriter
{
    public static string Render(
        IReadOnlyList<string> headers,
        IReadOnlyList<IReadOnlyList<string>> rows,
        string indent = ""
    )
    {
        var widths = headers.Select(h => h.Length).ToArray();
        foreach (var row in rows)
            for (var i = 0; i < widths.Length; i++)
                widths[i] = Math.Max(widths[i], row[i].Length);

        var sb = new StringBuilder();
        AppendRow(sb, headers, widths, indent);
        foreach (var row in rows)
            AppendRow(sb, row, widths, indent);
        return sb.ToString();
    }

    private static void AppendRow(
        StringBuilder sb,
        IReadOnlyList<string> cells,
        int[] widths,
        string indent
    )
    {
        sb.Append(indent);
        for (var i = 0; i < widths.Length; i++)
        {
            // Cột cuối không đệm khoảng trắng thừa.
            sb.Append(i == widths.Length - 1 ? cells[i] : cells[i].PadRight(widths[i] + 2));
        }
        sb.AppendLine();
    }
}
