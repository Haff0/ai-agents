using System.Security.Cryptography;
using System.Text;
using Hrm.Application.Abstractions.Diagnostics;
using Hrm.Domain.Diagnostics;

namespace Hrm.Infrastructure.Diagnostics;

/// <summary>Only HRM owns the shared volume. It must never be mounted inside the AI sandbox.</summary>
public sealed class FileArtifactStore(RunDiagnosticsOptions options, RunArtifactIndex index, SafeRunText safe) : IArtifactStore
{
    public async Task<bool> PutTextAsync(RunCaptureContext context, string name, string text, CancellationToken ct)
    {
        if (!options.Enabled) return false;
        if (name == "transcript.jsonl") throw new ArgumentException("Transcript is append-only through its writer.");
        var path = PathFor(context, name, create: true);
        var prepared = safe.Prepare(context, text, options.MaxArtifactBytes, name.EndsWith(".json", StringComparison.Ordinal));
        if (!await index.CreateAsync(context, name, ct)) return false;
        var bytes = Encoding.UTF8.GetBytes(prepared.Text);
        await using (var file = NewFile(path))
        {
            await file.WriteAsync(bytes, ct); await file.FlushAsync(ct);
        }
        await index.UpdateAsync(context, name, bytes.Length, 0, prepared.Truncated, true, Hash(bytes), ct);
        return true;
    }
    internal async Task<FileStream?> CreateTranscriptAsync(RunCaptureContext context, CancellationToken ct)
    {
        if (!options.Enabled) return null;
        var path = PathFor(context, "transcript.jsonl", create: true);
        if (!await index.CreateAsync(context, "transcript.jsonl", ct)) return null;
        return NewFile(path);
    }
    public Task<IReadOnlyList<ArtifactInfo>> ListAsync(RunCaptureContext context, CancellationToken ct) => index.ListAsync(context, ct);
    public async Task<Stream?> OpenAsync(RunCaptureContext context, string name, CancellationToken ct)
    {
        var path = PathFor(context, name, create: false);
        var metadata = (await index.ListAsync(context, ct)).SingleOrDefault(a => a.Name == name);
        if (metadata is null || name != "transcript.jsonl" && !metadata.Sealed || !File.Exists(path)) return null;
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 16384, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (file.Length > (name == "transcript.jsonl" ? options.MaxTranscriptBytes : options.MaxArtifactBytes)) { await file.DisposeAsync(); throw new IOException("Artifact exceeds storage policy."); }
        return file;
    }
    public async Task DeleteAsync(RunCaptureContext context, string name, CancellationToken ct)
    {
        var path = PathFor(context, name, create: false);
        if (File.Exists(path)) File.Delete(path);
        // Only remove the durable cleanup index after deletion succeeded (missing file is idempotent).
        await index.RemoveAsync(context, name, ct);
        var root = Path.GetFullPath(options.RootPath).TrimEnd(Path.DirectorySeparatorChar);
        for (var directory = Path.GetDirectoryName(path); directory is not null && directory != root; directory = Path.GetDirectoryName(directory))
        {
            try { if (!Directory.Exists(directory) || Directory.EnumerateFileSystemEntries(directory).Any()) break; Directory.Delete(directory); }
            catch (IOException) { break; }
        }
    }
    internal string PathFor(RunCaptureContext context, string name, bool create)
    {
        if (!RunArtifact.ValidName(name) || new[] { context.TenantId, context.ProjectId, context.WorkRequestId, context.RunId }.Contains(Guid.Empty))
            throw new ArgumentException("Invalid artifact identity or name.");
        var root = Path.GetFullPath(options.RootPath);
        CheckParents(root);
        var parts = new[] { context.TenantId, context.ProjectId, context.WorkRequestId, context.RunId }.Select(g => g.ToString("N"));
        var directory = root;
        if (create) PrivateDirectory(directory);
        foreach (var part in parts)
        {
            directory = Path.Combine(directory, part); CheckParents(directory);
            if (create) PrivateDirectory(directory);
        }
        var path = Path.Combine(directory, name); CheckParents(path); return path;
    }
    internal static void CheckParents(string path)
    {
        for (var current = path; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
        {
            var info = new FileInfo(current);
            if (info.LinkTarget is not null || info.Exists && (info.Attributes & FileAttributes.ReparsePoint) != 0
                || Directory.Exists(current) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Symbolic links are not allowed in artifact storage.");
        }
    }
    private static void PrivateDirectory(string path)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(path);
        else Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
    private static FileStream NewFile(string path)
    {
        var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 16384, FileOptions.Asynchronous);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        return stream;
    }
    internal static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}
