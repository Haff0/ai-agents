using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Hrm.Cli.Config;
using Hrm.Tests.Workspace;

namespace Hrm.Tests.Cli;

public class SettingsResolverTests
{
    private static string? Env(string name) =>
        name switch
        {
            EnvVars.Url => "http://env.example/",
            EnvVars.ApiKey => "env-key",
            _ => null,
        };

    [Fact]
    public void OptionBeatsEnvBeatsFile()
    {
        var file = new StoredConfig("http://file.example/", "file-key");

        var fromOption = SettingsResolver.Resolve("http://opt.example/", "opt-key", Env, file);
        Assert.Equal(
            ("http://opt.example/", "option"),
            (fromOption.Url.Value, fromOption.Url.Source)
        );
        Assert.Equal(("opt-key", "option"), (fromOption.ApiKey.Value, fromOption.ApiKey.Source));

        var fromEnv = SettingsResolver.Resolve(null, null, Env, file);
        Assert.Equal(("http://env.example/", "env"), (fromEnv.Url.Value, fromEnv.Url.Source));
        Assert.Equal(("env-key", "env"), (fromEnv.ApiKey.Value, fromEnv.ApiKey.Source));

        var fromFile = SettingsResolver.Resolve(null, null, _ => null, file);
        Assert.Equal(("http://file.example/", "file"), (fromFile.Url.Value, fromFile.Url.Source));
        Assert.Equal(("file-key", "file"), (fromFile.ApiKey.Value, fromFile.ApiKey.Source));
    }

    [Fact]
    public void BlankValuesAreTreatedAsMissing()
    {
        var resolved = SettingsResolver.Resolve("  ", "", _ => "   ", new StoredConfig());

        Assert.False(resolved.Url.HasValue);
        Assert.False(resolved.ApiKey.HasValue);
        Assert.Equal("none", resolved.Url.Source);
    }

    [Theory]
    [InlineData("http://localhost:5140", true)]
    [InlineData("https://api.example.com/hrm", true)]
    [InlineData("localhost:5140", false)]
    [InlineData("ftp://x/", false)]
    [InlineData("not a url", false)]
    [InlineData("", false)]
    public void TryParseUrl_AcceptsOnlyHttpUrls(string value, bool valid) =>
        Assert.Equal(valid, SettingsResolver.TryParseUrl(value, out _, out _));

    [Theory]
    [InlineData("http://localhost:5140/", false)]
    [InlineData("http://127.0.0.1:5140/", false)]
    [InlineData("https://api.example.com/", false)]
    [InlineData("http://api.example.com/", true)]
    public void IsInsecureRemote_FlagsPlainHttpToNonLoopback(string url, bool insecure) =>
        Assert.Equal(insecure, SettingsResolver.IsInsecureRemote(new Uri(url)));
}

public class ConfigStoreTests : IDisposable
{
    private readonly TempDir _tmp = new();

    public void Dispose() => _tmp.Dispose();

    private string ConfigPath => Path.Combine(_tmp.Path, "home", ".aitask", "config.json");

    [Fact]
    public void MissingFile_LoadsAsEmpty() =>
        Assert.Equal(new StoredConfig(), new ConfigStore(ConfigPath).Load());

    [Fact]
    public void NullPath_LoadsAsEmpty_AndRefusesToSave()
    {
        var store = new ConfigStore(null);

        Assert.Equal(new StoredConfig(), store.Load());
        Assert.Throws<ConfigException>(() => store.Save(new StoredConfig("http://x/", "k")));
    }

    [Fact]
    public void SaveThenLoad_RoundTrips_AndCreatesTheDirectory()
    {
        var store = new ConfigStore(ConfigPath);

        store.Save(new StoredConfig("http://localhost:5140/", "k-1"));
        store.Save(new StoredConfig("http://localhost:5140/", "k-2")); // ghi đè file đã có

        Assert.Equal(new StoredConfig("http://localhost:5140/", "k-2"), store.Load());
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(ConfigPath)!, "*.tmp")); // không để sót file tạm
    }

    [Fact]
    public void CorruptFile_ThrowsWithoutOverwriting()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
        File.WriteAllText(ConfigPath, "{ not json");

        var ex = Assert.Throws<ConfigException>(() => new ConfigStore(ConfigPath).Load());

        Assert.Contains("not valid JSON", ex.Message);
        Assert.Equal("{ not json", File.ReadAllText(ConfigPath));
    }

    [Fact]
    public void SavedFile_IsRestrictedToTheOwner()
    {
        new ConfigStore(ConfigPath).Save(new StoredConfig("http://x/", "k"));

        if (OperatingSystem.IsWindows())
        {
            AssertWindowsAclIsOwnerOnly(ConfigPath);
        }
        else
        {
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite,
                File.GetUnixFileMode(ConfigPath)
            );
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                File.GetUnixFileMode(Path.GetDirectoryName(ConfigPath)!)
            );
        }
    }

    [SupportedOSPlatform("windows")]
    private static void AssertWindowsAclIsOwnerOnly(string path)
    {
        var security = new FileInfo(path).GetAccessControl();
        var me = WindowsIdentity.GetCurrent().User!;
        var rules = security
            .GetAccessRules(true, true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .Where(r => r.AccessControlType == AccessControlType.Allow)
            .ToList();

        Assert.True(
            security.AreAccessRulesProtected,
            "ACL không được kế thừa quyền từ thư mục cha"
        );
        Assert.NotEmpty(rules);
        Assert.All(rules, r => Assert.Equal(me, r.IdentityReference));
    }

    [Fact]
    public void PermissionWarning_FiresOnlyWhenOthersCanRead_OnUnix()
    {
        if (OperatingSystem.IsWindows())
            return; // chmod kiểu Unix không áp dụng

        var store = new ConfigStore(ConfigPath);
        store.Save(new StoredConfig("http://x/", "k"));
        Assert.Null(store.PermissionWarning());

        File.SetUnixFileMode(
            ConfigPath,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead
        );
        Assert.Contains("chmod 600", store.PermissionWarning());
    }

    [Fact]
    public void DefaultPath_IsUnderTheUserProfile()
    {
        var path = ConfigStore.DefaultPath();

        Assert.NotNull(path);
        Assert.EndsWith(Path.Combine(".aitask", "config.json"), path);
    }
}
