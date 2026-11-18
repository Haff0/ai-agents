using Hrm.Cli.Config;

namespace Hrm.Cli;

/// <summary>Mọi thứ chạm ra ngoài (IO, môi trường, thời gian, file) gom lại một chỗ để test thay thế được.</summary>
internal sealed class CliRuntime
{
    public CliRuntime(
        HttpClient http,
        TextWriter stdout,
        TextWriter stderr,
        Func<string?> readStdin,
        Func<string, string?> env,
        AitaskOptions options
    )
    {
        Http = http;
        Out = stdout;
        Err = stderr;
        ReadStdin = readStdin;
        Env = env;
        Options = options;
        ConfigStore = new ConfigStore(options.ConfigPath);
        Delay = options.Delay ?? Task.Delay;
        ReadSecret = options.ReadSecret ?? (_ => readStdin()?.Split('\n', 2)[0].Trim());
    }

    public HttpClient Http { get; }
    public TextWriter Out { get; }
    public TextWriter Err { get; }
    public Func<string?> ReadStdin { get; }
    public Func<string, string?> Env { get; }
    public AitaskOptions Options { get; }
    public ConfigStore ConfigStore { get; }
    public Func<TimeSpan, CancellationToken, Task> Delay { get; }
    public Func<string, string?> ReadSecret { get; }
}
