using System.Text;
using System.Threading.Channels;

namespace RunsReader;

// One browser connection to a session. Output arrives as raw bytes: first the replay of the ring buffer, then live chunks.
public sealed class PtyAttachment
{
    public Channel<byte[]> Output { get; } =
        Channel.CreateBounded<byte[]>(
            new BoundedChannelOptions(1024)
            {
                SingleReader = true,
                FullMode = BoundedChannelFullMode.DropOldest,
            }
        );

    // True when a newer connection took this one's place.
    public bool Replaced { get; internal set; }
}

// A shell on a pseudo console, its input audit and a ring buffer of recent output. It outlives individual WebSocket connections.
public sealed class PtySession : IDisposable
{
    public const int ReplayBytes = 64 * 1024;
    public const short MinCols = 20,
        MaxCols = 500,
        MinRows = 5,
        MaxRows = 200;

    private readonly object gate = new();
    private readonly object inputGate = new();
    private readonly ConPtyProcess process;
    private readonly PtyRingBuffer ring = new(ReplayBytes);
    private readonly InputLineTracker lines = new();
    private readonly ShellAuditWriter audit;
    private readonly Thread reader;
    private PtyAttachment? current;
    private DateTime idleSinceUtc = DateTime.UtcNow;
    private int disposed;
    private int endedRaised;

    private PtySession(
        string runId,
        string workingDirectory,
        ConPtyProcess process,
        ShellAuditWriter audit
    )
    {
        RunId = runId;
        WorkingDirectory = workingDirectory;
        this.process = process;
        this.audit = audit;
        reader = new Thread(PumpOutput) { IsBackground = true, Name = "pty-reader-" + runId };
    }

    public string RunId { get; }
    public string WorkingDirectory { get; }
    public int ProcessId => process.ProcessId;
    public bool HasExited => Volatile.Read(ref disposed) != 0 || process.HasExited;

    // The time since which no socket has been attached; null while one is attached.
    public DateTime? IdleSinceUtc
    {
        get
        {
            lock (gate)
                return current is null ? idleSinceUtc : null;
        }
    }

    // Raised once, when the shell process exits or the session is disposed.
    public event Action<PtySession>? Ended;

    public static PtySession Start(
        string runId,
        string shellPath,
        string workingDirectory,
        short cols,
        short rows,
        ShellAuditWriter audit
    )
    {
        var environment = new Dictionary<string, string> { ["RUNS_DASHBOARD_RUN_ID"] = runId };
        var process = ConPtyProcess.Start(
            "\"" + shellPath + "\" -NoLogo",
            workingDirectory,
            environment,
            ClampCols(cols),
            ClampRows(rows)
        );
        var session = new PtySession(runId, workingDirectory, process, audit);
        process.Exited += session.OnProcessExited;
        session.reader.Start();
        if (process.HasExited)
            session.OnProcessExited();
        return session;
    }

    public static short ClampCols(int cols) => (short)Math.Clamp(cols, MinCols, MaxCols);

    public static short ClampRows(int rows) => (short)Math.Clamp(rows, MinRows, MaxRows);

    // Makes the new connection the only live one (the previous one is completed and flagged as replaced) and queues the replay first.
    public PtyAttachment Attach()
    {
        var attachment = new PtyAttachment();
        lock (gate)
        {
            if (current is not null)
            {
                current.Replaced = true;
                current.Output.Writer.TryComplete();
            }
            var replay = ring.ToArray();
            // The ring starts at an arbitrary byte; drop the tail of a character that was cut in half.
            var skip = 0;
            while (skip < replay.Length && skip < 3 && (replay[skip] & 0xC0) == 0x80)
                skip++;
            if (replay.Length > skip)
                attachment.Output.Writer.TryWrite(replay[skip..]);
            current = attachment;
            if (outputEnded)
                attachment.Output.Writer.TryComplete();
        }
        return attachment;
    }

    public void Detach(PtyAttachment attachment)
    {
        lock (gate)
        {
            if (ReferenceEquals(current, attachment))
            {
                current = null;
                idleSinceUtc = DateTime.UtcNow;
            }
        }
        attachment.Output.Writer.TryComplete();
    }

    public bool IsCurrent(PtyAttachment attachment)
    {
        lock (gate)
            return ReferenceEquals(current, attachment);
    }

    public void WriteInput(string data)
    {
        if (string.IsNullOrEmpty(data) || HasExited)
            return;
        try
        {
            lock (inputGate)
            {
                var bytes = new UTF8Encoding(false).GetBytes(data);
                process.Input.Write(bytes);
                process.Input.Flush();
            }
        }
        catch (Exception)
        {
            return; /* the shell is gone or going; the exit path ends the session */
        }
        try
        {
            foreach (var line in lines.Feed(data))
                audit.Write(RunId, WorkingDirectory, line);
        }
        catch (Exception)
        { /* never let auditing affect the shell */
        }
    }

    public void Resize(int cols, int rows)
    {
        if (HasExited)
            return;
        try
        {
            process.Resize(ClampCols(cols), ClampRows(rows));
        }
        catch (Exception) { }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;
        process.Terminate();
        if (
            reader.IsAlive
            && Thread.CurrentThread != reader
            && !reader.Join(TimeSpan.FromSeconds(5))
        )
            return; // reader still blocked: leave handles to the process exit
        process.Dispose();
        RaiseEnded();
    }

    private bool outputEnded;

    private void PumpOutput()
    {
        var buffer = new byte[4096];
        try
        {
            while (true)
            {
                var read = process.Output.Read(buffer, 0, buffer.Length);
                if (read <= 0)
                    break;
                var chunk = buffer.AsSpan(0, read).ToArray();
                lock (gate)
                {
                    ring.Append(chunk);
                    current?.Output.Writer.TryWrite(chunk);
                }
            }
        }
        catch (Exception)
        { /* pipe closed */
        }
        finally
        {
            lock (gate)
            {
                outputEnded = true;
                current?.Output.Writer.TryComplete();
            }
            RaiseEnded();
        }
    }

    private void OnProcessExited()
    {
        // Let the remaining output drain: closing the console ends the output pipe once everything has been read.
        process.CloseConsole();
        RaiseEnded();
    }

    private void RaiseEnded()
    {
        if (Interlocked.Exchange(ref endedRaised, 1) != 0)
            return;
        Ended?.Invoke(this);
    }
}
