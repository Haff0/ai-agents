namespace RunsReader;

// Decides which shell to run and where; kept apart from the registry so tests can substitute it.
public class PtySessionFactory(ReaderOptions options, RunsStore store, ShellAuditWriter audit)
{
    public virtual PtySession Create(string runId, short cols, short rows)
    {
        var shell =
            FindShell()
            ?? throw new FileNotFoundException(
                "Neither pwsh.exe nor powershell.exe was found on PATH."
            );
        return PtySession.Start(runId, shell, WorkingDirectoryFor(runId), cols, rows, audit);
    }

    // The run's worktree when it exists on disk, otherwise the kit root.
    public string WorkingDirectoryFor(string runId)
    {
        var worktree = store.Worktree(runId);
        return !string.IsNullOrWhiteSpace(worktree) && Directory.Exists(worktree)
            ? Path.GetFullPath(worktree)
            : options.KitRoot;
    }

    public static string? FindShell()
    {
        var directories = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(
            Path.PathSeparator,
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
        );
        foreach (var name in new[] { "pwsh.exe", "powershell.exe" })
        foreach (var directory in directories)
        {
            try
            {
                var candidate = Path.Combine(directory.Trim('"'), name);
                if (File.Exists(candidate))
                    return candidate;
            }
            catch (ArgumentException)
            { /* malformed PATH entry */
            }
        }
        return null;
    }
}

// One shell session per run id, kept in memory across WebSocket connections.
public sealed class PtyRegistry : IDisposable
{
    public static readonly TimeSpan DefaultIdleTimeout = TimeSpan.FromMinutes(60);

    private readonly object gate = new();
    private readonly Dictionary<string, PtySession> sessions = new(StringComparer.Ordinal);
    private readonly PtySessionFactory factory;
    private readonly TimeSpan idleTimeout;
    private readonly Timer sweeper;
    private bool disposed;

    public PtyRegistry(PtySessionFactory factory, TimeSpan? idleTimeout = null)
    {
        this.factory = factory;
        this.idleTimeout = idleTimeout ?? DefaultIdleTimeout;
        sweeper = new Timer(
            _ => Sweep(DateTime.UtcNow),
            null,
            TimeSpan.FromMinutes(1),
            TimeSpan.FromMinutes(1)
        );
    }

    // Returns the live session of the run, or starts a fresh one when there is none or the old shell exited.
    public PtySession GetOrCreate(string runId, short cols, short rows, out bool created)
    {
        PtySession? stale = null;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (sessions.TryGetValue(runId, out var existing))
            {
                if (!existing.HasExited)
                {
                    created = false;
                    return existing;
                }
                stale = existing;
                sessions.Remove(runId);
            }
            var session = factory.Create(runId, cols, rows);
            session.Ended += OnEnded;
            sessions[runId] = session;
            created = true;
            if (stale is not null)
                DisposeInBackground(stale);
            return session;
        }
    }

    // Ends the run's session if there is one.
    public bool End(string runId)
    {
        PtySession? session;
        lock (gate)
        {
            if (!sessions.Remove(runId, out session))
                return false;
        }
        DisposeInBackground(session);
        return true;
    }

    public bool Has(string runId)
    {
        lock (gate)
            return sessions.TryGetValue(runId, out var session) && !session.HasExited;
    }

    // Disposes sessions whose shell exited or that have had no socket for the idle timeout.
    public void Sweep(DateTime nowUtc)
    {
        List<PtySession> expired = [];
        lock (gate)
        {
            foreach (var pair in sessions.ToArray())
            {
                var idleSince = pair.Value.IdleSinceUtc;
                if (
                    pair.Value.HasExited
                    || (idleSince is { } since && nowUtc - since >= idleTimeout)
                )
                {
                    sessions.Remove(pair.Key);
                    expired.Add(pair.Value);
                }
            }
        }
        foreach (var session in expired)
            DisposeInBackground(session);
    }

    public void Dispose()
    {
        PtySession[] all;
        lock (gate)
        {
            if (disposed)
                return;
            disposed = true;
            all = sessions.Values.ToArray();
            sessions.Clear();
        }
        sweeper.Dispose();
        foreach (var session in all)
            session.Dispose();
    }

    private void OnEnded(PtySession session)
    {
        lock (gate)
        {
            if (
                sessions.TryGetValue(session.RunId, out var registered)
                && ReferenceEquals(registered, session)
            )
                sessions.Remove(session.RunId);
        }
        DisposeInBackground(session);
    }

    private static void DisposeInBackground(PtySession session) => Task.Run(session.Dispose);
}
