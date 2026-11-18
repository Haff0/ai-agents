using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

// Thin client for the resident shell-audit daemon (plan 047 follow-up, see ai/hooks/audit-daemon).
// Registered as the PreToolUse hook command. Forwards the hook payload (stdin) to the daemon over a named pipe and
// replays its stdout/stderr/exit code. The daemon runs the same Invoke-ShellAudit as ai/hooks/shell-audit-hook.ps1.
// Falls back to running that script directly (the old slow path) when the daemon cannot be reached, and always when
// AI_SHELL_ROUTE=1 (routing depends on the caller's environment, which the daemon does not have).
// Build: ai/hooks/audit-daemon/Install-AuditDaemon.ps1
static class AuditClient
{
    const int CreateNoWindow = 0x08000000;
    const int CreateBreakawayFromJob = 0x01000000;

    static readonly string User = Environment.UserName;
    static readonly string PipeName = "AiKit-audit-" + User;
    static readonly string MutexName = "Global\\AiKit-AuditDaemon-" + User;
    static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

    static int Main()
    {
        byte[] payload;
        using (var ms = new MemoryStream())
        {
            Console.OpenStandardInput().CopyTo(ms);
            payload = ms.ToArray();
        }

        string repo = Environment.GetEnvironmentVariable("CLAUDE_PROJECT_DIR");
        if (string.IsNullOrEmpty(repo))
            repo = Directory.GetCurrentDirectory();
        string hook = Path.Combine(repo, "ai", "hooks", "shell-audit-hook.ps1");
        string daemon = Path.Combine(repo, "ai", "hooks", "audit-daemon", "audit-daemon.ps1");

        if (Environment.GetEnvironmentVariable("AI_SHELL_ROUTE") == "1")
            return RunDirect(hook, payload);

        int? code = Call(payload, 150);
        if (code.HasValue)
            return code.Value;

        if (DaemonAlive())
        {
            // Busy (single request at a time) - wait for a free pipe instance.
            code = Call(payload, 2000);
            if (code.HasValue)
                return code.Value;
        }
        else if (!RecentlyFailed() && File.Exists(daemon))
        {
            Spawn(daemon, hook);
            code = CallUntil(payload, 4000);
            if (code.HasValue)
                return code.Value;
            MarkFailed();
        }

        return RunDirect(hook, payload);
    }

    static int? CallUntil(byte[] payload, int totalMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < totalMs)
        {
            int? code = Call(payload, 250);
            if (code.HasValue)
                return code;
            Thread.Sleep(100);
        }
        return null;
    }

    static int? Call(byte[] payload, int connectMs)
    {
        try
        {
            using (var c = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut))
            {
                c.Connect(connectMs);
                var bw = new BinaryWriter(c, Utf8, true);
                bw.Write(payload.Length);
                bw.Write(payload);
                bw.Flush();
                var br = new BinaryReader(c, Utf8, true);
                int code = br.ReadInt32();
                string stdout = br.ReadString();
                string stderr = br.ReadString();
                Emit(stdout, stderr);
                return code;
            }
        }
        catch (Exception)
        {
            return null;
        }
    }

    static void Emit(string stdout, string stderr)
    {
        if (stdout.Length > 0)
            WriteTo(Console.OpenStandardOutput(), stdout + "\n");
        if (stderr.Length > 0)
            WriteTo(Console.OpenStandardError(), stderr + "\n");
    }

    static void WriteTo(Stream s, string text)
    {
        byte[] b = Utf8.GetBytes(text);
        s.Write(b, 0, b.Length);
        s.Flush();
    }

    static bool DaemonAlive()
    {
        try
        {
            Mutex.OpenExisting(MutexName).Close();
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    static string FailMarker()
    {
        return Path.Combine(
            Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? Path.GetTempPath(),
            "AiKit",
            "audit-daemon.failed"
        );
    }

    static bool RecentlyFailed()
    {
        try
        {
            return File.Exists(FailMarker())
                && (DateTime.UtcNow - File.GetLastWriteTimeUtc(FailMarker())).TotalMinutes < 10;
        }
        catch (Exception)
        {
            return false;
        }
    }

    static void MarkFailed()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FailMarker()));
            File.WriteAllText(FailMarker(), DateTime.UtcNow.ToString("o"));
        }
        catch (Exception) { }
    }

    // The daemon must not inherit this process's stdin/stdout/stderr pipes: Claude Code waits for them to close.
    // Process.Start would pass inheritable handles on, so call CreateProcess with bInheritHandles = false.
    static void Spawn(string daemonScript, string hookScript)
    {
        string exe = Path.Combine(
            Environment.SystemDirectory,
            "WindowsPowerShell",
            "v1.0",
            "powershell.exe"
        );
        var cmd = new StringBuilder(
            "\""
                + exe
                + "\" -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \""
                + daemonScript
                + "\" -Hook \""
                + hookScript
                + "\""
        );
        var si = new STARTUPINFO();
        si.cb = Marshal.SizeOf(typeof(STARTUPINFO));
        PROCESS_INFORMATION pi;
        // A job object may forbid breakaway; retry without it.
        if (
            !CreateProcessW(
                null,
                cmd,
                IntPtr.Zero,
                IntPtr.Zero,
                false,
                CreateNoWindow | CreateBreakawayFromJob,
                IntPtr.Zero,
                null,
                ref si,
                out pi
            )
        )
        {
            cmd = new StringBuilder(cmd.ToString());
            if (
                !CreateProcessW(
                    null,
                    cmd,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    false,
                    CreateNoWindow,
                    IntPtr.Zero,
                    null,
                    ref si,
                    out pi
                )
            )
                return;
        }
        CloseHandle(pi.hProcess);
        CloseHandle(pi.hThread);
    }

    // Old behaviour: run shell-audit-hook.ps1 in a fresh Windows PowerShell and relay its result.
    static int RunDirect(string hookScript, byte[] payload)
    {
        try
        {
            try
            {
                Console.InputEncoding = new UTF8Encoding(false);
            }
            catch (Exception) { }
            var psi = new ProcessStartInfo();
            psi.FileName = Path.Combine(
                Environment.SystemDirectory,
                "WindowsPowerShell",
                "v1.0",
                "powershell.exe"
            );
            psi.Arguments = "-NoProfile -File \"" + hookScript + "\"";
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardInput = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            using (var p = Process.Start(psi))
            {
                p.StandardInput.BaseStream.Write(payload, 0, payload.Length);
                p.StandardInput.BaseStream.Flush();
                p.StandardInput.Close();
                string stdout = p.StandardOutput.ReadToEnd();
                string stderr = p.StandardError.ReadToEnd();
                p.WaitForExit();
                Emit(stdout.TrimEnd(), stderr.TrimEnd());
                return p.ExitCode;
            }
        }
        catch (Exception)
        {
            return 0; // fail-open, same as an internal hook failure
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct STARTUPINFO
    {
        public int cb;
        public string lpReserved;
        public string lpDesktop;
        public string lpTitle;
        public int dwX,
            dwY,
            dwXSize,
            dwYSize,
            dwXCountChars,
            dwYCountChars,
            dwFillAttribute,
            dwFlags;
        public short wShowWindow,
            cbReserved2;
        public IntPtr lpReserved2,
            hStdInput,
            hStdOutput,
            hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PROCESS_INFORMATION
    {
        public IntPtr hProcess,
            hThread;
        public int dwProcessId,
            dwThreadId;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateProcessW(
        string lpApplicationName,
        StringBuilder lpCommandLine,
        IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes,
        bool bInheritHandles,
        int dwCreationFlags,
        IntPtr lpEnvironment,
        string lpCurrentDirectory,
        ref STARTUPINFO lpStartupInfo,
        out PROCESS_INFORMATION lpProcessInformation
    );

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr h);
}
