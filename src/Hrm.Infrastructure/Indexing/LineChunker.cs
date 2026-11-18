using Hrm.Application.Abstractions.Indexing;

namespace Hrm.Infrastructure.Indexing;

/// <summary>
/// Chia theo cửa sổ dòng có chồng lấn cho mọi ngôn ngữ (và làm phương án dự phòng cho C#). Mỗi chunk không vượt
/// <c>MaxChunkChars</c>; một dòng dài hơn giới hạn (file minified) bị cắt để không phá kích thước chunk.
/// </summary>
public sealed class LineChunker : IChunker
{
    private readonly int _window;
    private readonly int _overlap;
    private readonly int _maxChars;
    private readonly int _maxChunks;

    public LineChunker(IndexingOptions options)
    {
        _window = Math.Max(1, options.LineWindow);
        _overlap = Math.Clamp(options.LineOverlap, 0, _window - 1);
        _maxChars = Math.Max(200, options.MaxChunkChars);
        _maxChunks = Math.Max(1, options.MaxChunksPerFile);
    }

    public IReadOnlyList<CodeChunk> Chunk(string path, string text)
    {
        var language = LanguageMap.FromPath(path);
        var result = new List<CodeChunk>();
        foreach (var (start, end, content) in Split(text, firstLine: 1))
        {
            result.Add(new CodeChunk(path, start, end, language, "lines", content));
            if (result.Count >= _maxChunks)
                break;
        }

        return result;
    }

    /// <summary>
    /// Chia <paramref name="text"/> thành các cửa sổ dòng. <paramref name="firstLine"/> là số dòng (1-based) của dòng đầu tiên của
    /// <paramref name="text"/> trong file gốc, để chunk con của một method dài vẫn mang số dòng đúng.
    /// </summary>
    public IEnumerable<(int Start, int End, string Content)> Split(string text, int firstLine)
    {
        var lines = SplitLines(text);
        var count = lines.Count;
        var index = 0;

        while (index < count)
        {
            var end = index;
            var chars = 0;
            while (end < count && end - index < _window)
            {
                var length = lines[end].Length + 1;
                if (end > index && chars + length > _maxChars)
                    break;
                chars += length;
                end++;
            }

            var slice = lines.GetRange(index, end - index);
            var content = string.Join('\n', slice);
            if (content.Length > _maxChars)
                content = content[.._maxChars];

            if (!string.IsNullOrWhiteSpace(content))
                yield return (firstLine + index, firstLine + end - 1, content);

            if (end >= count)
                yield break;

            // Chồng lấn không vượt 1/3 chunk: chunk ngắn vì dòng dài sẽ không lặp lại gần hết nội dung.
            var overlap = Math.Min(_overlap, (end - index) / 3);
            index = Math.Max(index + 1, end - overlap);
        }
    }

    private static List<string> SplitLines(string text)
    {
        var lines = new List<string>(text.Split('\n'));
        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].EndsWith('\r'))
                lines[i] = lines[i][..^1];
        }

        // Ký tự xuống dòng cuối file không tạo thêm một dòng rỗng.
        if (lines.Count > 0 && lines[^1].Length == 0)
            lines.RemoveAt(lines.Count - 1);
        return lines;
    }
}

/// <summary>Ánh xạ phần mở rộng sang tên ngôn ngữ ghi vào payload (<c>file_type</c>/<c>language</c>).</summary>
public static class LanguageMap
{
    private static readonly Dictionary<string, string> Map = new(StringComparer.OrdinalIgnoreCase)
    {
        [".cs"] = "csharp",
        [".csx"] = "csharp",
        [".razor"] = "razor",
        [".cshtml"] = "razor",
        [".sql"] = "sql",
        [".json"] = "json",
        [".yml"] = "yaml",
        [".yaml"] = "yaml",
        [".xml"] = "xml",
        [".csproj"] = "xml",
        [".props"] = "xml",
        [".targets"] = "xml",
        [".md"] = "markdown",
        [".ts"] = "typescript",
        [".tsx"] = "typescript",
        [".js"] = "javascript",
        [".jsx"] = "javascript",
        [".mjs"] = "javascript",
        [".py"] = "python",
        [".java"] = "java",
        [".kt"] = "kotlin",
        [".go"] = "go",
        [".rs"] = "rust",
        [".rb"] = "ruby",
        [".php"] = "php",
        [".c"] = "c",
        [".h"] = "c",
        [".cpp"] = "cpp",
        [".hpp"] = "cpp",
        [".sh"] = "shell",
        [".ps1"] = "powershell",
        [".psm1"] = "powershell",
        [".dockerfile"] = "dockerfile",
        [".toml"] = "toml",
        [".ini"] = "ini",
        [".html"] = "html",
        [".css"] = "css",
        [".scss"] = "scss",
        [".vue"] = "vue",
        [".proto"] = "protobuf",
    };

    public static string FromPath(string path)
    {
        var name = path[(path.LastIndexOf('/') + 1)..];
        var dot = name.LastIndexOf('.');
        var key = dot > 0 ? name[dot..] : "." + name;
        return Map.TryGetValue(key, out var language)
            ? language
            : (dot > 0 ? name[(dot + 1)..].ToLowerInvariant() : "text");
    }
}
