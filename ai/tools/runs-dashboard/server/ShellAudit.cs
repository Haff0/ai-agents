using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RunsReader;

// Masks secrets in a command line. The rules are a port of Hide-Secret in ai/hooks/shell-audit-hook.ps1; keep both lists in step.
public static class SecretMasker
{
    private const string Mask = "[REDACTED]";
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(200);

    private static readonly Regex[] Rules =
    [
        Rule(
            """-----BEGIN [A-Z0-9 ]*PRIVATE KEY(?: BLOCK)?-----[\s\S]*?(?:-----END [A-Z0-9 ]*PRIVATE KEY(?: BLOCK)?-----|\z)"""
        ),
        Rule("""\b(?:AKIA|ASIA)[0-9A-Z]{16}\b"""),
        Rule("""\bsk-(?:proj-|live-|test-|ant-)?[A-Za-z0-9_\-]{16,}"""),
        Rule("""\bAIza[0-9A-Za-z_\-]{20,}"""),
        Rule("""\b(?:gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{40,})"""),
        Rule("""\bglpat-[A-Za-z0-9_\-]{20,}"""),
        Rule("""\bxox[abprs]-[A-Za-z0-9\-]{10,}"""),
        Rule("""\beyJ[A-Za-z0-9_\-]{10,}\.eyJ[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}"""),
        Rule("""(?i)\bbearer\s+(?<value>[A-Za-z0-9._~+/=\-]{12,})"""),
        Rule("""\b[A-Za-z][A-Za-z0-9+.\-]*://[^/\s:@"'<>]+:(?<value>[^/\s:@"'<>]{3,})@"""),
        Rule(
            """(?i)\b(?:password|passwd|pwd|token|secret|api[_\-]?key|access[_\-]?token|refresh[_\-]?token|client[_\-]?secret|auth[_\-]?token)(?:\\?["'])?\s*[:=]\s*(?:\\?["'])?(?<value>[^\s"'\\,;{}<>$]{4,})"""
        ),
    ];

    public static string Hide(string text)
    {
        if (string.IsNullOrEmpty(text))
            return text;
        foreach (var rule in Rules)
        {
            try
            {
                text = rule.Replace(text, Evaluate);
            }
            catch (RegexMatchTimeoutException)
            {
                return Mask;
            }
        }
        return text;
    }

    private static Regex Rule(string pattern) =>
        new(pattern, RegexOptions.CultureInvariant, RegexTimeout);

    private static string Evaluate(Match match)
    {
        var value = match.Groups["value"];
        if (!value.Success)
            return Mask;
        return match.Value[..(value.Index - match.Index)]
            + Mask
            + match.Value[(value.Index - match.Index + value.Length)..];
    }
}

// Rebuilds the command lines a user typed from the raw input stream: Enter completes a line, Backspace edits it, Ctrl+C drops it, escape sequences (arrows, function keys) are skipped.
// Tab completion and history recall are applied by the shell, so the audited line can differ from what actually ran; it is a best-effort record.
public sealed class InputLineTracker
{
    private const int MaxLineLength = 8192;
    private readonly StringBuilder line = new();
    private bool afterCarriageReturn;
    private bool inEscape;
    private bool inCsi;
    private bool inOsc;

    public IReadOnlyList<string> Feed(string data)
    {
        var completed = new List<string>();
        foreach (var ch in data)
        {
            if (inOsc)
            {
                if (ch == '\a' || ch == '\u001b')
                {
                    inOsc = false;
                    inEscape = ch == '\u001b';
                }
                continue;
            }
            if (inCsi)
            {
                if (ch is >= '@' and <= '~')
                    inCsi = false;
                continue;
            }
            if (inEscape)
            {
                inEscape = false;
                if (ch == '[')
                    inCsi = true;
                else if (ch == ']')
                    inOsc = true;
                else if (ch == 'O')
                    inCsi = true; // SS3 sequences end with one final byte, handled like a CSI
                continue;
            }
            if (ch == '\u001b')
            {
                inEscape = true;
                continue;
            }
            if (ch == '\r')
            {
                afterCarriageReturn = true;
                var text = line.ToString().Trim();
                line.Clear();
                if (text.Length > 0)
                    completed.Add(text);
                continue;
            }
            if (ch == '\n')
            {
                // A "\r\n" pair is one Enter; a lone "\n" (pasted text) also completes a line.
                if (!afterCarriageReturn)
                {
                    var text = line.ToString().Trim();
                    line.Clear();
                    if (text.Length > 0)
                        completed.Add(text);
                }
                afterCarriageReturn = false;
                continue;
            }
            afterCarriageReturn = false;
            if (ch is '\b' or '\u007f')
            {
                if (line.Length > 0)
                    line.Length--;
                continue;
            }
            if (ch == '\u0003')
            {
                line.Clear();
                continue;
            }
            if (char.IsControl(ch) && ch != '\t')
                continue;
            if (line.Length < MaxLineLength)
                line.Append(ch);
        }
        return completed;
    }
}

// Appends one JSON record per completed command line to the shared shell audit log (same folder and file layout as ai/hooks/shell-audit-hook.ps1).
public class ShellAuditWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
    private readonly object gate = new();

    public static string AuditDirectory()
    {
        var configured = Environment.GetEnvironmentVariable("AI_SHELL_AUDIT_DIR");
        if (!string.IsNullOrWhiteSpace(configured))
            return configured;
        var localAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (string.IsNullOrWhiteSpace(localAppData))
            localAppData = Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData
            );
        return Path.Combine(localAppData, "AiKit", "audit");
    }

    // Never throws: a failed audit write must not block or break the shell.
    public virtual void Write(string runId, string cwd, string commandLine)
    {
        try
        {
            var record = new
            {
                ts = DateTimeOffset.Now.ToString("o"),
                type = "dashboard-shell",
                source = "runs-dashboard",
                runId,
                cwd,
                command = SecretMasker.Hide(commandLine),
            };
            var bytes = new UTF8Encoding(false).GetBytes(
                JsonSerializer.Serialize(record, JsonOptions) + "\n"
            );
            var dir = AuditDirectory();
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, DateTime.Now.ToString("yyyy-MM-dd") + ".jsonl");
            lock (gate)
            {
                using var stream = new FileStream(
                    file,
                    FileMode.Append,
                    FileAccess.Write,
                    FileShare.ReadWrite
                );
                stream.Write(bytes);
            }
        }
        catch (Exception)
        { /* audit is best effort */
        }
    }
}
