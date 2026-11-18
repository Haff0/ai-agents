using System.Text;
using Hrm.Cli;
using Hrm.Cli.Config;

try
{
    Console.OutputEncoding = new UTF8Encoding(false);
}
catch (IOException)
{ /* không có console gắn kèm (CI, pipe): giữ mặc định */
}

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    // Lần Ctrl+C đầu: dừng êm (huỷ lời gọi đang chạy). Lần hai: để hệ điều hành kết thúc tiến trình.
    if (cts.IsCancellationRequested)
        return;
    e.Cancel = true;
    cts.Cancel();
};

using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
{
    Timeout = TimeSpan.FromSeconds(60),
};
var app = new AitaskApp(
    http,
    Console.Out,
    Console.Error,
    () => Console.In.ReadToEnd(),
    Environment.GetEnvironmentVariable,
    new AitaskOptions { ConfigPath = ConfigStore.DefaultPath(), ReadSecret = ReadSecret }
);
return await app.RunAsync(args, cts.Token);

/// <summary>Đọc API key: một dòng từ stdin nếu bị pipe; nếu chạy tương tác thì hỏi và ẩn ký tự gõ.</summary>
static string? ReadSecret(string prompt)
{
    if (Console.IsInputRedirected)
        return Console.In.ReadLine();

    Console.Error.Write(prompt);
    var secret = new StringBuilder();
    while (true)
    {
        var key = Console.ReadKey(intercept: true);
        if (key.Key == ConsoleKey.Enter)
            break;
        if (key.Key == ConsoleKey.Backspace)
        {
            if (secret.Length > 0)
                secret.Length--;
        }
        else if (!char.IsControl(key.KeyChar))
        {
            secret.Append(key.KeyChar);
        }
    }
    Console.Error.WriteLine();
    return secret.ToString();
}
