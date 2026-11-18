using Hrm.Application.Abstractions.Workspace;

namespace Hrm.Infrastructure.Workspace;

/// <summary>
/// Khoá độc quyền giữa các process bằng một file (FileShare.None: sharing violation trên Windows, flock trên Linux).
/// Được nhả tự động khi process chết, nên Worker bị kill -9 không để lại khoá treo.
/// </summary>
internal sealed class FileLock : IAsyncDisposable
{
    private readonly FileStream _stream;
    private int _closed;
    internal bool IsHeld => Volatile.Read(ref _closed) == 0;

    private FileLock(FileStream stream) => _stream = stream;

    public static FileLock TryAcquire(string path) =>
        new(new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1));

    public static async Task<FileLock> AcquireAsync(
        string path,
        TimeSpan timeout,
        CancellationToken ct
    )
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var stream = new FileStream(
                    path,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    1
                );
                return new FileLock(stream);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(50, ct);
            }
            catch (IOException ex)
            {
                throw new WorkspaceException(
                    $"Không lấy được khoá repo '{Path.GetFileName(path)}' sau {timeout.TotalSeconds:0}s: {ex.Message}"
                );
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 0)
            _stream.Dispose();
        return ValueTask.CompletedTask;
    }
}
