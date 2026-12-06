using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace RunsReader;

// A child process attached to a Windows pseudo console (ConPTY). Input is what the user types, Output is the terminal byte stream (UTF-8, ANSI).
public sealed class ConPtyProcess : IDisposable
{
    private readonly object gate = new();
    private readonly SafeFileHandle inputHandle;
    private readonly SafeFileHandle outputHandle;
    private readonly ManualResetEvent exitEvent;
    private readonly RegisteredWaitHandle exitWait;
    private IntPtr pseudoConsole;
    private IntPtr processHandle;
    private Task? closeConsoleTask;
    private int terminated;
    private bool disposed;

    private ConPtyProcess(
        IntPtr pseudoConsole,
        IntPtr processHandle,
        int processId,
        SafeFileHandle inputHandle,
        SafeFileHandle outputHandle
    )
    {
        this.pseudoConsole = pseudoConsole;
        this.processHandle = processHandle;
        this.inputHandle = inputHandle;
        this.outputHandle = outputHandle;
        ProcessId = processId;
        Input = new FileStream(inputHandle, FileAccess.Write, 1, false);
        Output = new FileStream(outputHandle, FileAccess.Read, 1, false);
        exitEvent = new ManualResetEvent(false)
        {
            SafeWaitHandle = new SafeWaitHandle(processHandle, ownsHandle: false),
        };
        exitWait = ThreadPool.RegisterWaitForSingleObject(
            exitEvent,
            (_, _) => Exited?.Invoke(),
            null,
            Timeout.Infinite,
            executeOnlyOnce: true
        );
    }

    public int ProcessId { get; }
    public Stream Input { get; }
    public Stream Output { get; }

    // Raised on a thread-pool thread once the process has exited (not when the console is closed).
    public event Action? Exited;

    public bool HasExited
    {
        get
        {
            lock (gate)
                return processHandle == IntPtr.Zero
                    || ConPtyNative.WaitForSingleObject(processHandle, 0)
                        == ConPtyNative.WaitObject0;
        }
    }

    public static ConPtyProcess Start(
        string commandLine,
        string workingDirectory,
        IReadOnlyDictionary<string, string> extraEnvironment,
        short cols,
        short rows
    )
    {
        SafeFileHandle? ptyInputRead = null,
            ptyInputWrite = null,
            ptyOutputRead = null,
            ptyOutputWrite = null;
        var pseudoConsole = IntPtr.Zero;
        var attributeList = IntPtr.Zero;
        var environment = IntPtr.Zero;
        var info = new ConPtyNative.ProcessInformation();
        var started = false;
        try
        {
            if (!ConPtyNative.CreatePipe(out ptyInputRead, out ptyInputWrite, IntPtr.Zero, 0))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "CreatePipe (input) failed.");
            if (!ConPtyNative.CreatePipe(out ptyOutputRead, out ptyOutputWrite, IntPtr.Zero, 0))
                throw new Win32Exception(
                    Marshal.GetLastWin32Error(),
                    "CreatePipe (output) failed."
                );
            var hr = ConPtyNative.CreatePseudoConsole(
                new ConPtyNative.Coord { X = cols, Y = rows },
                ptyInputRead,
                ptyOutputWrite,
                0,
                out pseudoConsole
            );
            if (hr != 0)
                throw new Win32Exception(hr, "CreatePseudoConsole failed.");
            // The pseudo console holds its own duplicates of its pipe ends.
            ptyInputRead.Dispose();
            ptyOutputWrite.Dispose();

            var size = IntPtr.Zero;
            ConPtyNative.InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
            attributeList = Marshal.AllocHGlobal(size);
            if (!ConPtyNative.InitializeProcThreadAttributeList(attributeList, 1, 0, ref size))
                throw new Win32Exception(
                    Marshal.GetLastWin32Error(),
                    "InitializeProcThreadAttributeList failed."
                );
            if (
                !ConPtyNative.UpdateProcThreadAttribute(
                    attributeList,
                    0,
                    ConPtyNative.ProcThreadAttributePseudoConsole,
                    pseudoConsole,
                    (IntPtr)IntPtr.Size,
                    IntPtr.Zero,
                    IntPtr.Zero
                )
            )
                throw new Win32Exception(
                    Marshal.GetLastWin32Error(),
                    "UpdateProcThreadAttribute failed."
                );

            var startup = new ConPtyNative.StartupInfoEx { lpAttributeList = attributeList };
            startup.StartupInfo.cb = Marshal.SizeOf<ConPtyNative.StartupInfoEx>();
            environment = Marshal.StringToHGlobalUni(BuildEnvironmentBlock(extraEnvironment));
            var command = (commandLine + "\0").ToCharArray();
            if (
                !ConPtyNative.CreateProcessW(
                    null,
                    command,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    false,
                    ConPtyNative.ExtendedStartupInfoPresent | ConPtyNative.CreateUnicodeEnvironment,
                    environment,
                    workingDirectory,
                    ref startup,
                    out info
                )
            )
                throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateProcessW failed.");
            started = true;
            ConPtyNative.CloseHandle(info.hThread);
            ShellJob.Assign(info.hProcess);

            var process = new ConPtyProcess(
                pseudoConsole,
                info.hProcess,
                info.dwProcessId,
                ptyInputWrite,
                ptyOutputRead
            );
            pseudoConsole = IntPtr.Zero; // now owned by the instance
            return process;
        }
        catch
        {
            if (started)
            {
                try
                {
                    using var orphan = Process.GetProcessById(info.dwProcessId);
                    orphan.Kill(true);
                }
                catch (Exception) { }
                ConPtyNative.CloseHandle(info.hProcess);
            }
            if (pseudoConsole != IntPtr.Zero)
                ConPtyNative.ClosePseudoConsole(pseudoConsole);
            ptyInputRead?.Dispose();
            ptyInputWrite?.Dispose();
            ptyOutputRead?.Dispose();
            ptyOutputWrite?.Dispose();
            throw;
        }
        finally
        {
            if (environment != IntPtr.Zero)
                Marshal.FreeHGlobal(environment);
            if (attributeList != IntPtr.Zero)
            {
                ConPtyNative.DeleteProcThreadAttributeList(attributeList);
                Marshal.FreeHGlobal(attributeList);
            }
        }
    }

    public void Resize(short cols, short rows)
    {
        lock (gate)
        {
            if (pseudoConsole == IntPtr.Zero)
                return;
            ConPtyNative.ResizePseudoConsole(
                pseudoConsole,
                new ConPtyNative.Coord { X = cols, Y = rows }
            );
        }
    }

    // Kills the process tree if it is still running and closes the pseudo console so the output pipe reaches end of stream.
    public void Terminate()
    {
        if (Interlocked.Exchange(ref terminated, 1) != 0)
            return;
        if (!HasExited)
        {
            try
            {
                using var process = Process.GetProcessById(ProcessId);
                process.Kill(true);
            }
            catch (Exception)
            { /* already gone */
            }
        }
        CloseConsole();
    }

    // Closes the pseudo console without killing the process; used once the process has already exited so the remaining output can drain.
    public void CloseConsole()
    {
        lock (gate)
        {
            if (pseudoConsole == IntPtr.Zero)
                return;
            var console = pseudoConsole;
            pseudoConsole = IntPtr.Zero;
            // ClosePseudoConsole can block until the output pipe is drained, so it must not run on the caller's thread.
            closeConsoleTask = Task.Run(() => ConPtyNative.ClosePseudoConsole(console));
        }
    }

    // Terminates, then releases every handle. The caller must have stopped reading Output first.
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
                return;
            disposed = true;
        }
        Terminate();
        try
        {
            closeConsoleTask?.Wait(TimeSpan.FromSeconds(3));
        }
        catch (AggregateException) { }
        exitWait.Unregister(null);
        exitEvent.Dispose();
        Input.Dispose();
        Output.Dispose();
        inputHandle.Dispose();
        outputHandle.Dispose();
        lock (gate)
        {
            if (processHandle != IntPtr.Zero)
                ConPtyNative.CloseHandle(processHandle);
            processHandle = IntPtr.Zero;
        }
    }

    private static string BuildEnvironmentBlock(IReadOnlyDictionary<string, string> extra)
    {
        var variables = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
            if (entry.Key is string key && !string.IsNullOrEmpty(key))
                variables[key] = entry.Value as string ?? "";
        foreach (var pair in extra)
            variables[pair.Key] = pair.Value;
        var builder = new StringBuilder();
        foreach (var pair in variables)
            builder.Append(pair.Key).Append('=').Append(pair.Value).Append('\0');
        return builder.Append('\0').ToString();
    }
}
