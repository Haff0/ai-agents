namespace Hrm.Cli.Config;

public static class EnvVars
{
    public const string Url = "AITASK_URL";
    public const string ApiKey = "AITASK_API_KEY";
}

/// <summary>Một giá trị cấu hình và nguồn của nó: <c>option</c>, <c>env</c>, <c>file</c> hoặc <c>none</c>.</summary>
public sealed record Setting(string? Value, string Source)
{
    public static readonly Setting None = new(null, "none");

    public bool HasValue => !string.IsNullOrWhiteSpace(Value);
}

public sealed record ResolvedSettings(Setting Url, Setting ApiKey);

public static class SettingsResolver
{
    /// <summary>Ưu tiên: tham số dòng lệnh &gt; biến môi trường &gt; <c>~/.aitask/config.json</c>.</summary>
    public static ResolvedSettings Resolve(
        string? urlOption,
        string? apiKeyOption,
        Func<string, string?> env,
        StoredConfig file
    ) =>
        new(
            Pick(urlOption, env(EnvVars.Url), file.Url),
            Pick(apiKeyOption, env(EnvVars.ApiKey), file.ApiKey)
        );

    private static Setting Pick(string? option, string? env, string? file)
    {
        if (!string.IsNullOrWhiteSpace(option))
            return new Setting(option.Trim(), "option");
        if (!string.IsNullOrWhiteSpace(env))
            return new Setting(env.Trim(), "env");
        if (!string.IsNullOrWhiteSpace(file))
            return new Setting(file.Trim(), "file");
        return Setting.None;
    }

    /// <summary>Chấp nhận http/https tuyệt đối; trả lỗi dễ hiểu nếu không hợp lệ.</summary>
    public static bool TryParseUrl(string? value, out Uri uri, out string error)
    {
        uri = null!;
        error = string.Empty;
        if (
            string.IsNullOrWhiteSpace(value)
            || !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var parsed)
            || (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps)
        )
        {
            error = $"API url is not a valid http(s) address: '{value}'.";
            return false;
        }

        uri = parsed;
        return true;
    }

    /// <summary>Gửi API key qua HTTP thường tới máy khác là rủi ro lộ key; localhost thì chấp nhận được.</summary>
    public static bool IsInsecureRemote(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttp && !uri.IsLoopback;
}
