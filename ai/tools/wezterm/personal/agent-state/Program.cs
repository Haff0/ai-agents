// Claude Code hook helper. Usage: agent-state.exe <prompt|notify|stop>, hook JSON on stdin.
// Writes %LOCALAPPDATA%\AiKit\agents\<session_id>.json = {session_id, cwd, state, message, epoch} so WezTerm can show
// which Claude sessions are working, waiting for you, or idle. Never fails the hook: any error exits 0 silently.
using System.Text;
using System.Text.Json;

try
{
    var evt = args.Length > 0 ? args[0] : "";
    string input;
    using (var stdin = Console.OpenStandardInput())
    using (var reader = new StreamReader(stdin, new UTF8Encoding(false)))
        input = reader.ReadToEnd();

    using var doc = JsonDocument.Parse(input);
    var root = doc.RootElement;
    string Get(string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? ""
            : "";

    var sessionId = Get("session_id");
    var safe = new string(sessionId.Where(c => char.IsLetterOrDigit(c) || c == '-').ToArray());
    if (safe.Length == 0)
        return;

    var type = Get("notification_type");
    var state = evt switch
    {
        "prompt" => "working",
        "stop" => "idle",
        // permission_prompt / elicitation_dialog need you; idle_prompt and auth messages do not change the state.
        "notify" => type is "" or "permission_prompt" or "elicitation_dialog" ? "waiting" : "",
        _ => "",
    };
    if (state.Length == 0)
        return;

    var dir = Path.Combine(
        Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? ".",
        "AiKit",
        "agents"
    );
    Directory.CreateDirectory(dir);
    var json = JsonSerializer.Serialize(
        new
        {
            session_id = sessionId,
            cwd = Get("cwd"),
            state,
            message = state == "waiting" ? Get("message") : "",
            epoch = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
        }
    );
    var path = Path.Combine(dir, safe + ".json");
    var tmp = path + ".tmp";
    File.WriteAllText(tmp, json, new UTF8Encoding(false));
    File.Move(tmp, path, overwrite: true);
}
catch (Exception ex)
{
    // never break Claude Code because of a status file; leave a breadcrumb for debugging
    try
    {
        File.AppendAllText(
            Path.Combine(Path.GetTempPath(), "agent-state.err"),
            DateTime.Now.ToString("o") + " " + ex + Environment.NewLine
        );
    }
    catch { }
}
