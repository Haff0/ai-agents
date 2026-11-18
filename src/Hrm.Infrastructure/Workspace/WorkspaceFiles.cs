using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Workspace;

namespace Hrm.Infrastructure.Workspace;

internal sealed record WorkspaceOwner(Guid WorkRequestId, string RepoPath);

internal static class WorkspaceFiles
{
    internal static readonly StringComparison Comparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    internal static string Key(string path) =>
        Convert
            .ToHexString(
                SHA256.HashData(
                    Encoding.UTF8.GetBytes(
                        OperatingSystem.IsWindows()
                            ? Path.GetFullPath(path).ToUpperInvariant()
                            : Path.GetFullPath(path)
                    )
                )
            )
            .ToLowerInvariant();

    internal static bool IsLink(string path) =>
        (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    internal static string Safe(string root, string path)
    {
        root = Path.GetFullPath(root);
        var full = Path.GetFullPath(path);
        if (
            !full.StartsWith(
                root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                Comparison
            )
        )
            throw new WorkspaceException("Path escapes workspace root.");
        var cursor = root;
        if (Directory.Exists(cursor) && IsLink(cursor))
            throw new WorkspaceException("Workspace root is a link.");
        foreach (var segment in Path.GetRelativePath(root, full).Split(Path.DirectorySeparatorChar))
        {
            cursor = Path.Combine(cursor, segment);
            if ((Directory.Exists(cursor) || File.Exists(cursor)) && IsLink(cursor))
                throw new WorkspaceException("Workspace path contains a symlink/junction.");
        }
        return full;
    }

    internal static string LockPath(string root, string path, string kind)
    {
        if (kind == "repo")
            return Safe(root, path + ".lock"); // keep the existing cross-process Git lock path

        var dir = Safe(root, Path.Combine(root, ".locks"));
        Directory.CreateDirectory(dir);
        return Safe(root, Path.Combine(dir, Key(path) + "." + kind));
    }

    internal static string Marker(string root, string path, string kind)
    {
        var dir = Safe(root, Path.Combine(root, ".metadata"));
        Directory.CreateDirectory(dir);
        return Safe(root, Path.Combine(dir, Key(path) + "." + kind));
    }

    internal static void TouchRepo(string root, string repo) =>
        File.WriteAllText(Marker(root, repo, "used"), DateTime.UtcNow.ToString("O"));

    internal static void WriteOwner(string root, string run, Guid owner, string repo) =>
        File.WriteAllText(
            Marker(root, run, "owner"),
            JsonSerializer.Serialize(new WorkspaceOwner(owner, repo))
        );

    internal static Guid Owner(string root, string run, Guid fallback)
    {
        var file = Marker(root, run, "owner");
        if (!File.Exists(file))
            return fallback;
        return JsonSerializer.Deserialize<WorkspaceOwner>(File.ReadAllText(file))?.WorkRequestId
            ?? throw new WorkspaceException("Invalid workspace owner marker.");
    }

    internal static IEnumerable<string> Entries(string parent, bool runs)
    {
        if (!Directory.Exists(parent) || IsLink(parent))
            yield break;
        var root = Path.GetDirectoryName(parent)!;
        bool Leaf(string value) =>
            runs ? Guid.TryParseExact(value, "N", out _) : Regex.IsMatch(value, "^[0-9a-f]{16}$");
        foreach (var dir in Directory.EnumerateDirectories(parent))
        {
            if (IsLink(dir))
                continue;
            var name = Path.GetFileName(dir);
            var tenantNamespace = Regex.IsMatch(name, "^[0-9a-f]{16}-[0-9a-f]{16}$");
            var children = Directory
                .EnumerateDirectories(dir)
                .Where(child =>
                    !IsLink(child)
                    && Leaf(Path.GetFileName(child))
                    && (
                        tenantNamespace || File.Exists(Marker(root, child, runs ? "owner" : "used"))
                    )
                )
                .ToList();
            if (tenantNamespace || children.Count > 0)
            {
                foreach (var child in children)
                    yield return child;
            }
            else if (Leaf(name))
                yield return dir;
        }
    }

    internal static long Size(string dir)
    {
        if (!Directory.Exists(dir) || IsLink(dir))
            return 0;
        long sum = 0;
        foreach (var entry in Directory.EnumerateFileSystemEntries(dir))
        {
            if (IsLink(entry))
                continue;
            sum = checked(
                sum + (Directory.Exists(entry) ? Size(entry) : new FileInfo(entry).Length)
            );
        }
        return sum;
    }

    internal static void Delete(string path)
    {
        if (IsLink(path))
            throw new WorkspaceException("Refusing to delete a linked workspace root.");
        foreach (var entry in Directory.EnumerateFileSystemEntries(path))
        {
            if (IsLink(entry))
            {
                if (Directory.Exists(entry))
                    Directory.Delete(entry);
                else
                    File.Delete(entry);
            }
            else if (Directory.Exists(entry))
                Delete(entry);
            else
            {
                File.SetAttributes(entry, FileAttributes.Normal);
                File.Delete(entry);
            }
        }
        Directory.Delete(path);
    }

    internal static FileLock? TryLock(string path)
    {
        try
        {
            return FileLock.TryAcquire(path);
        }
        catch (IOException)
        {
            return null;
        }
    }
}
