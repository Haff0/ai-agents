using System.CommandLine;
using System.Text.Json;
using Hrm.Cli.Client;
using Hrm.Cli.Config;

namespace Hrm.Cli.Commands;

/// <summary>Quản lý cấu hình người dùng: <c>login</c>, <c>logout</c>, <c>config</c>. API key không bao giờ được in ra.</summary>
internal static class AccountCommands
{
    public static Command Login(CliHost host)
    {
        var command = new Command(
            "login",
            "Save the API url and key to the config file (owner-only permissions)."
        );
        var noVerify = new Option<bool>("--no-verify")
        {
            Description = "Save without checking the credentials against the API.",
        };
        command.Options.Add(noVerify);
        command.SetAction((parse, ct) => LoginAsync(host, noVerify, parse, ct));
        return command;
    }

    private static async Task<int> LoginAsync(
        CliHost host,
        Option<bool> noVerify,
        ParseResult parse,
        CancellationToken ct
    )
    {
        StoredConfig file;
        try
        {
            file = host.Rt.ConfigStore.Load();
        }
        catch (ConfigException ex)
        {
            return host.GeneralError(ex.Message);
        }

        var (baseUri, urlExit) = ResolveBaseUri(host, parse, file);
        if (urlExit is { } urlFailed)
            return urlFailed;

        var key = ReadNewApiKey(host, parse);
        if (string.IsNullOrEmpty(key))
            return host.UsageError(
                "no API key provided: type it at the prompt, pipe it on stdin, or set AITASK_API_KEY."
            );

        if (SettingsResolver.IsInsecureRemote(baseUri!))
            host.Err.WriteLine(
                $"warning: {baseUri!.Host} is reached over plain http; the API key will travel unencrypted."
            );

        if (!parse.GetValue(noVerify) && await VerifyAsync(host, baseUri!, key, ct) is { } failed)
            return failed;

        try
        {
            host.Rt.ConfigStore.Save(new StoredConfig(baseUri!.ToString(), key));
        }
        catch (ConfigException ex)
        {
            return host.GeneralError(ex.Message);
        }

        await host.Out.WriteLineAsync(
            parse.GetValue(host.Json)
                ? JsonSerializer.Serialize(
                    new { url = baseUri.ToString(), configFile = host.Rt.ConfigStore.Path }
                )
                : $"logged in to {baseUri}; API key saved to {host.Rt.ConfigStore.Path}"
        );
        return ExitCodes.Ok;
    }

    private static (Uri? BaseUri, int? Exit) ResolveBaseUri(
        CliHost host,
        ParseResult parse,
        StoredConfig file
    )
    {
        var resolved = SettingsResolver.Resolve(parse.GetValue(host.Url), null, host.Rt.Env, file);
        if (!resolved.Url.HasValue)
            return (
                null,
                host.UsageError("API url is not configured: pass --url <url> (or set AITASK_URL).")
            );
        return SettingsResolver.TryParseUrl(resolved.Url.Value, out var baseUri, out var urlError)
            ? (baseUri, null)
            : (null, host.UsageError(urlError));
    }

    /// <summary>Khóa mới: --api-key &gt; AITASK_API_KEY &gt; nhập tay (ẩn) / stdin. Không dùng khoá cũ trong file.</summary>
    private static string? ReadNewApiKey(CliHost host, ParseResult parse)
    {
        var key = parse.GetValue(host.ApiKey);
        if (!string.IsNullOrWhiteSpace(key))
            host.Err.WriteLine(
                "warning: --api-key is visible in shell history and process lists; omit it to be prompted instead."
            );
        key = string.IsNullOrWhiteSpace(key) ? host.Rt.Env(EnvVars.ApiKey) : key;
        key = string.IsNullOrWhiteSpace(key) ? host.Rt.ReadSecret("API key: ") : key;
        return key?.Trim();
    }

    /// <summary>Kiểm tra thông tin đăng nhập với API; trả mã thoát nếu thất bại (không lưu gì).</summary>
    private static async Task<int?> VerifyAsync(
        CliHost host,
        Uri baseUri,
        string key,
        CancellationToken ct
    )
    {
        var check = await new AitaskClient(host.Rt.Http, baseUri, key).PingAsync(ct);
        if (check is null)
            return null;
        host.Err.WriteLine($"error: login failed: {check.Message}");
        if (check.Kind is ApiErrorKind.Network or ApiErrorKind.Server or ApiErrorKind.Unexpected)
            host.Err.WriteLine(
                "Nothing was saved. Use --no-verify to save the credentials anyway."
            );
        return ExitCodes.ForError(check);
    }

    public static Command Logout(CliHost host)
    {
        var command = new Command(
            "logout",
            "Remove the saved API key from the config file (the url is kept)."
        );
        command.SetAction(
            async (parse, ct) =>
            {
                try
                {
                    var file = host.Rt.ConfigStore.Load();
                    if (string.IsNullOrWhiteSpace(file.ApiKey))
                    {
                        await host.Out.WriteLineAsync("not logged in: no API key is saved.");
                        return ExitCodes.Ok;
                    }

                    host.Rt.ConfigStore.Save(file with { ApiKey = null });
                    await host.Out.WriteLineAsync(
                        $"API key removed from {host.Rt.ConfigStore.Path}"
                    );
                    return ExitCodes.Ok;
                }
                catch (ConfigException ex)
                {
                    host.Err.WriteLine($"error: {ex.Message}");
                    return ExitCodes.Error;
                }
            }
        );
        return command;
    }

    public static Command Config(CliHost host)
    {
        var command = new Command(
            "config",
            "Show the effective configuration and where each value comes from (never prints the API key)."
        );
        command.SetAction(
            async (parse, ct) =>
            {
                StoredConfig file;
                try
                {
                    file = host.Rt.ConfigStore.Load();
                }
                catch (ConfigException ex)
                {
                    host.Err.WriteLine($"error: {ex.Message}");
                    return ExitCodes.Error;
                }

                var s = SettingsResolver.Resolve(
                    parse.GetValue(host.Url),
                    parse.GetValue(host.ApiKey),
                    host.Rt.Env,
                    file
                );
                var path = host.Rt.ConfigStore.Path;
                var exists = path is not null && File.Exists(path);

                if (parse.GetValue(host.Json))
                {
                    await host.Out.WriteLineAsync(
                        JsonSerializer.Serialize(
                            new
                            {
                                url = s.Url.Value,
                                urlSource = s.Url.Source,
                                apiKey = s.ApiKey.HasValue ? "set" : "not set",
                                apiKeySource = s.ApiKey.Source,
                                configFile = path,
                                configFileExists = exists,
                            }
                        )
                    );
                    return ExitCodes.Ok;
                }

                await host.Out.WriteLineAsync(
                    $"url:     {s.Url.Value ?? "(not set)"}  [{s.Url.Source}]"
                );
                await host.Out.WriteLineAsync(
                    $"api key: {(s.ApiKey.HasValue ? "set" : "(not set)")}  [{s.ApiKey.Source}]"
                );
                await host.Out.WriteLineAsync(
                    $"config:  {path ?? "(none)"}{(exists ? "" : " (does not exist)")}"
                );
                return ExitCodes.Ok;
            }
        );
        return command;
    }
}
