using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;

namespace Hrm.Cli.Config;

/// <summary>Nội dung <c>~/.aitask/config.json</c>.</summary>
public sealed record StoredConfig(string? Url = null, string? ApiKey = null);

public sealed class ConfigException : Exception
{
    public ConfigException(string message, Exception? inner = null)
        : base(message, inner) { }
}

/// <summary>
/// Đọc/ghi file cấu hình của người dùng. File chứa API key nên chỉ chủ sở hữu được đọc:
/// Unix tạo với mode 600 (thư mục 700); Windows tắt kế thừa ACL và chỉ cấp quyền cho người dùng hiện tại.
/// File được ghi qua file tạm cùng thư mục rồi đổi tên, nên không bao giờ có thời điểm key nằm trong file quyền rộng.
/// </summary>
public sealed class ConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    public ConfigStore(string? path) => Path = path;

    /// <summary>Đường dẫn file cấu hình; <c>null</c> nghĩa là không dùng file (ví dụ trong test).</summary>
    public string? Path { get; }

    /// <summary>Đường dẫn mặc định <c>~/.aitask/config.json</c>.</summary>
    public static string? DefaultPath()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return string.IsNullOrEmpty(home)
            ? null
            : System.IO.Path.Combine(home, ".aitask", "config.json");
    }

    /// <summary>File không tồn tại → cấu hình rỗng. File hỏng → <see cref="ConfigException"/> (không đoán mò, không ghi đè).</summary>
    public StoredConfig Load()
    {
        if (Path is null || !File.Exists(Path))
            return new StoredConfig();
        try
        {
            var text = File.ReadAllText(Path);
            if (string.IsNullOrWhiteSpace(text))
                return new StoredConfig();
            return JsonSerializer.Deserialize<StoredConfig>(text, JsonOptions)
                ?? new StoredConfig();
        }
        catch (JsonException ex)
        {
            throw new ConfigException(
                $"config file {Path} is not valid JSON; fix or delete it.",
                ex
            );
        }
        catch (IOException ex)
        {
            throw new ConfigException($"cannot read config file {Path}: {ex.Message}", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new ConfigException($"cannot read config file {Path}: {ex.Message}", ex);
        }
    }

    /// <summary>Cảnh báo nếu file chứa key mà nhóm/người khác đọc được (chỉ kiểm tra được trên Unix).</summary>
    public string? PermissionWarning()
    {
        if (Path is null || !File.Exists(Path) || OperatingSystem.IsWindows())
            return null;
        var mode = File.GetUnixFileMode(Path);
        const UnixFileMode loose =
            UnixFileMode.GroupRead
            | UnixFileMode.GroupWrite
            | UnixFileMode.GroupExecute
            | UnixFileMode.OtherRead
            | UnixFileMode.OtherWrite
            | UnixFileMode.OtherExecute;
        return (mode & loose) == 0
            ? null
            : $"config file {Path} is readable by other users; run: chmod 600 \"{Path}\"";
    }

    public void Save(StoredConfig config)
    {
        if (Path is null)
            throw new ConfigException(
                "no config file location is available (cannot determine the home directory)."
            );
        try
        {
            var directory = System.IO.Path.GetDirectoryName(Path)!;
            if (OperatingSystem.IsWindows())
                Directory.CreateDirectory(directory);
            else
                Directory.CreateDirectory(
                    directory,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                );

            var temp = System.IO.Path.Combine(directory, $".config.{Guid.NewGuid():N}.tmp");
            try
            {
                CreateRestrictedFile(temp);
                File.WriteAllText(temp, JsonSerializer.Serialize(config, JsonOptions));
                File.Move(temp, Path, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp))
                    File.Delete(temp);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ConfigException($"cannot write config file {Path}: {ex.Message}", ex);
        }
    }

    private static void CreateRestrictedFile(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            using (File.Create(path)) { }
            RestrictToCurrentUser(path);
            return;
        }

        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
        };
        using (new FileStream(path, options)) { }
    }

    private static void RestrictToCurrentUser(string path)
    {
        if (!OperatingSystem.IsWindows())
            return;
        var user =
            WindowsIdentity.GetCurrent().User
            ?? throw new IOException("cannot determine the current Windows user.");
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(
            new FileSystemAccessRule(user, FileSystemRights.FullControl, AccessControlType.Allow)
        );
        new FileInfo(path).SetAccessControl(security);
    }
}
