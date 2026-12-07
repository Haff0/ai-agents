using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

// Thin client for the resident guard daemon (ai/hooks/guard-daemon). Registered as the PreToolUse hook command.
// It forwards the hook payload (stdin) plus the AI_* environment and the working directory to the daemon of this
// workspace over a named pipe, and replays the daemon's stdout, stderr and exit code. The daemon runs the same
// Invoke-PreToolHook as ai/hooks/pre-tool-hook.ps1.
// Fail closed: whenever the daemon cannot answer, the client runs pre-tool-hook.ps1 itself (the slow path, same verdict).
// If even that cannot run, the call is blocked (exit 2). AI_GUARD_DAEMON=0 and AI_SHELL_ROUTE=1 always take the slow path.
// Built by ai/hooks/guard-daemon/Install-GuardDaemon.ps1 with the .NET Framework compiler (C# 5): no newer syntax here.
static class GuardClient
{
    const int CreateNoWindow = 0x08000000;
    const int CreateBreakawayFromJob = 0x01000000;
    const int ReplyTimeoutMs = 20000;
    const int ColdStartMs = 15000;

    static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
    static string root;
    static string id;
    static string pipeName;
    static string mutexName;

    sealed class Reply
    {
        public int Code;
        public string StdOut;
        public string StdErr;
    }

    static int Main()
    {
        byte[] payload = ReadStdin();
        root = ResolveRoot();
        string dispatcher = Path.Combine(root, "ai", "hooks", "pre-tool-hook.ps1");
        string daemonScript = Path.Combine(root, "ai", "hooks", "guard-daemon", "guard-daemon.ps1");
        if (!File.Exists(dispatcher))
            return Block("pre-tool-hook.ps1 not found under " + root);

        id = SafeName(Environment.UserName) + "-" + RootId(root);
        pipeName = "AiKit-guard-" + id;
        mutexName = "Global\\AiKit-GuardDaemon-" + id;

        if (UsesSlowPath() || RecentlyFailed() || !File.Exists(daemonScript))
            return RunDirect(dispatcher, payload);

        Reply reply = Call(payload, 150);
        if (reply == null && DaemonAlive())
        {
            // Busy (one request at a time): wait for a free pipe instance.
            reply = Call(payload, 3000);
            if (reply == null)
                MarkFailed();
        }
        else if (reply == null)
        {
            if (Spawn(daemonScript))
                reply = CallUntil(payload, ColdStartMs);
            if (reply == null)
                MarkFailed();
        }

        if (reply == null)
            return RunDirect(dispatcher, payload);
        Emit(reply.StdOut, reply.StdErr);
        return reply.Code;
    }

    static bool UsesSlowPath()
    {
        return Environment.GetEnvironmentVariable("AI_GUARD_DAEMON") == "0"
            || Environment.GetEnvironmentVariable("AI_SHELL_ROUTE") == "1";
    }

    static byte[] ReadStdin()
    {
        using (var ms = new MemoryStream())
        {
            Console.OpenStandardInput().CopyTo(ms);
            return ms.ToArray();
        }
    }

    static string ResolveRoot()
    {
        string dir = Environment.GetEnvironmentVariable("CLAUDE_PROJECT_DIR");
        if (string.IsNullOrEmpty(dir))
            dir = Directory.GetCurrentDirectory();
        // Git Bash style "/c/Users/..." to "C:\Users\...".
        if (dir.Length >= 3 && dir[0] == '/' && char.IsLetter(dir[1]) && dir[2] == '/')
            dir = dir[1] + ":" + dir.Substring(2);
        return Path.GetFullPath(dir).TrimEnd('\\', '/');
    }

    static string RootId(string path)
    {
        using (var sha = SHA1.Create())
        {
            byte[] hash = sha.ComputeHash(Utf8.GetBytes(path.ToLowerInvariant()));
            return BitConverter.ToString(hash, 0, 4).Replace("-", "").ToLowerInvariant();
        }
    }

    static string SafeName(string name)
    {
        var sb = new StringBuilder();
        foreach (char c in name)
            sb.Append(char.IsLetterOrDigit(c) ? c : '_');
        return sb.ToString();
    }

    static Reply CallUntil(byte[] payload, int totalMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < totalMs)
        {
            Reply reply = Call(payload, 250);
            if (reply != null)
                return reply;
            Thread.Sleep(150);
        }
        return null;
    }

    // One request on a worker thread, so a hung daemon cannot hold the hook until the host times it out (which would let the call through).
    static Reply Call(byte[] payload, int connectMs)
    {
        Reply reply = null;
        var worker = new Thread(
            delegate()
            {
                reply = CallOnce(payload, connectMs);
            }
        );
        worker.IsBackground = true;
        worker.Start();
        return worker.Join(ReplyTimeoutMs + connectMs) ? reply : null;
    }

    static Reply CallOnce(byte[] payload, int connectMs)
    {
        try
        {
            using (var c = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut))
            {
                c.Connect(connectMs);
                var bw = new BinaryWriter(c, Utf8, true);
                bw.Write(root);
                bw.Write(Directory.GetCurrentDirectory());
                List<string[]> vars = ForwardedEnvironment();
                bw.Write(vars.Count);
                foreach (string[] pair in vars)
                {
                    bw.Write(pair[0]);
                    bw.Write(pair[1]);
                }
                bw.Write(payload.Length);
                bw.Write(payload);
                bw.Flush();

                var br = new BinaryReader(c, Utf8, true);
                var reply = new Reply();
                reply.Code = br.ReadInt32();
                reply.StdOut = br.ReadString();
                reply.StdErr = br.ReadString();
                return reply;
            }
        }
        catch (Exception)
        {
            return null;
        }
    }

    // The guards and the activity log read AI_* variables of the calling session; the daemon has none of its own.
    static List<string[]> ForwardedEnvironment()
    {
        var list = new List<string[]>();
        foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
        {
            string name = (string)e.Key;
            if (name.StartsWith("AI_", StringComparison.OrdinalIgnoreCase))
                list.Add(new string[] { name, (string)e.Value });
        }
        return list;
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

    static int Block(string reason)
    {
        Emit("", "[guard-client] call blocked: " + reason);
        return 2;
    }

    static bool DaemonAlive()
    {
        try
        {
            Mutex.OpenExisting(mutexName).Close();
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
            "guard-daemon-" + id + ".failed"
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

    // PowerShell 7 when installed (the guards are tested with it), otherwise Windows PowerShell.
    static string FindPowerShell()
    {
        string programFiles = Environment.GetEnvironmentVariable("ProgramFiles");
        if (!string.IsNullOrEmpty(programFiles))
        {
            string pwsh = Path.Combine(programFiles, "PowerShell", "7", "pwsh.exe");
            if (File.Exists(pwsh))
                return pwsh;
        }
        string path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (string dir in path.Split(';'))
        {
            try
            {
                string candidate = Path.Combine(dir.Trim().Trim('"'), "pwsh.exe");
                if (dir.Trim().Length > 0 && File.Exists(candidate))
                    return candidate;
            }
            catch (Exception) { }
        }
        return Path.Combine(
            Environment.SystemDirectory,
            "WindowsPowerShell",
            "v1.0",
            "powershell.exe"
        );
    }

    // The daemon must not inherit this process's stdin/stdout/stderr pipes: Claude Code waits for them to close.
    // Process.Start would pass inheritable handles on, so call CreateProcess with bInheritHandles = false.
    static bool Spawn(string daemonScript)
    {
        var cmd = new StringBuilder(
            "\""
                + FindPowerShell()
                + "\" -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \""
                + daemonScript
                + "\" -Root \""
                + root
                + "\" -Pipe \""
                + pipeName
                + "\" -MutexName \""
                + mutexName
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
                return false;
        }
        CloseHandle(pi.hProcess);
        CloseHandle(pi.hThread);
        return true;
    }

    // Slow path: run pre-tool-hook.ps1 in a fresh PowerShell and relay its result. Blocks when it cannot run at all.
    static int RunDirect(string dispatcher, byte[] payload)
    {
        try
        {
            // The stdin writer of Process uses Console.InputEncoding; UTF-8 with a byte order mark would put the mark in front of the JSON.
            try
            {
                Console.InputEncoding = Utf8;
            }
            catch (Exception) { }
            var psi = new ProcessStartInfo();
            psi.FileName = FindPowerShell();
            // Same wrapper as the plain PowerShell hook command: a dispatcher that cannot even load (exit 1 under -File,
            // which does not block) must block the call, so the exit code starts at 2 and only the script resets it.
            psi.Arguments =
                "-NoProfile -ExecutionPolicy Bypass -Command \"$global:LASTEXITCODE = 2; try { & '"
                + dispatcher.Replace("'", "''")
                + "' } catch { [Console]::Error.WriteLine('[guard-client] pre-tool-hook failed, call blocked: ' + $_) }; exit $LASTEXITCODE\"";
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardInput = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = Utf8;
            psi.StandardErrorEncoding = Utf8;
            using (var p = Process.Start(psi))
            {
                string stderr = "";
                var errReader = new Thread(
                    delegate()
                    {
                        stderr = p.StandardError.ReadToEnd();
                    }
                );
                errReader.Start();
                p.StandardInput.BaseStream.Write(payload, 0, payload.Length);
                p.StandardInput.BaseStream.Flush();
                // Close the stream, not the writer: closing the writer could still add an encoding preamble.
                p.StandardInput.BaseStream.Close();
                string stdout = p.StandardOutput.ReadToEnd();
                errReader.Join();
                p.WaitForExit();
                Emit(stdout.TrimEnd(), stderr.TrimEnd());
                return p.ExitCode;
            }
        }
        catch (Exception ex)
        {
            return Block("the guards could not run: " + ex.Message);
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
