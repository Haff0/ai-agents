namespace Hrm.Api.Configuration;

/// <summary>
/// Dev-only: nạp <c>.env.local</c> rồi <c>.env</c> vào biến môi trường của tiến trình để <c>dotnet run</c> trần cũng nhận cấu hình
/// (<c>Rabbit__Host</c> → <c>Rabbit:Host</c>). Biến đã có sẵn KHÔNG bị ghi đè; <c>.env.local</c> được nạp trước nên thắng <c>.env</c>.
/// Bỏ qua khi chạy trong container hoặc ngoài Development (Docker Compose tự truyền biến).
/// </summary>
public static class DotEnvLoader
{
    private static readonly string[] Files = [".env.local", ".env"];

    public static void LoadIfDevelopment()
    {
        var env = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT");
        if (!string.Equals(env, "Development", StringComparison.OrdinalIgnoreCase))
            return;
        if (Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") == "true")
            return;

        var dir = FindDirectory(new DirectoryInfo(Directory.GetCurrentDirectory()));
        if (dir is null)
            return;

        foreach (var name in Files)
        {
            var path = Path.Combine(dir.FullName, name);
            if (File.Exists(path))
                Load(path);
        }
    }

    private static DirectoryInfo? FindDirectory(DirectoryInfo? dir)
    {
        for (var i = 0; dir is not null && i < 6; i++, dir = dir.Parent)
        {
            if (Files.Any(f => File.Exists(Path.Combine(dir.FullName, f))))
                return dir;
        }
        return null;
    }

    private static void Load(string path)
    {
        foreach (var raw in File.ReadLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            var i = line.IndexOf('=');
            if (i < 1)
                continue;
            var key = line[..i].Trim();
            var value = line[(i + 1)..].Trim();
            if (value.Length >= 2 && value[0] == value[^1] && (value[0] == '"' || value[0] == '\''))
                value = value[1..^1];
            if (Environment.GetEnvironmentVariable(key) is null)
                Environment.SetEnvironmentVariable(key, value);
        }
    }
}
