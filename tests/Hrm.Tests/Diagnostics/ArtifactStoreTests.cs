using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hrm.Application.Abstractions.Diagnostics;
using Hrm.Infrastructure.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Tests.Diagnostics;

public sealed class ArtifactStoreTests
{
    [Fact]
    public async Task Store_scrubs_JSON_keys_values_and_escaped_secrets_and_preserves_immutable_bytes()
    {
        using var rig = new DiagnosticsRig(); await rig.SeedAsync();
        var value = "private-capture-value";
        var context = rig.Context with { SensitiveValues = [value] };
        var secret = "sk-" + new string('b', 30);
        Assert.True(await rig.Store.PutTextAsync(context, "result.json", "{\"" + secret + "\":\"\\u0073k-" + new string('b', 30) + "\",\"value\":\"private-capture-value\"}", default));
        Assert.False(await rig.Store.PutTextAsync(context, "result.json", "{\"overwritten\":true}", default));
        var stored = await rig.TextAsync("result.json"); Assert.DoesNotContain(secret, stored); Assert.DoesNotContain(value, stored);
        using var json = JsonDocument.Parse(stored); Assert.DoesNotContain("overwritten", stored);
        var info = Assert.Single(await rig.Store.ListAsync(context, default)); Assert.True(info.Sealed);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(stored))).ToLowerInvariant(), info.Sha256);
    }
    [Theory]
    [InlineData("../result.json")]
    [InlineData("/etc/passwd")]
    [InlineData("sub/result.json")]
    [InlineData("sub\\result.json")]
    [InlineData("%2e%2e%2fresult.json")]
    [InlineData("validation-100.json")]
    public async Task Traversal_or_unbounded_names_are_rejected_before_storage(string name)
    {
        using var rig = new DiagnosticsRig(); await rig.SeedAsync();
        await Assert.ThrowsAsync<ArgumentException>(() => rig.Store.PutTextAsync(rig.Context, name, "private", default));
        Assert.Empty(await rig.Store.ListAsync(rig.Context, default));
    }
    [Fact]
    public async Task UTF8_artifact_bounds_are_enforced_after_redaction_and_oversized_input_is_omitted()
    {
        using var rig = new DiagnosticsRig(o => { o.MaxArtifactBytes = 1024; o.MaxInputBytes = 4096; }); await rig.SeedAsync();
        var secret = "sk-" + new string('c', 30);
        await rig.Store.PutTextAsync(rig.Context, "changes.patch", secret + " " + new string('x', 3000), default);
        var text = await rig.TextAsync("changes.patch"); Assert.True(Encoding.UTF8.GetByteCount(text) <= 1024);
        Assert.DoesNotContain(secret, text); Assert.Contains("truncated", text);
        await rig.Store.PutTextAsync(rig.Context, "stdout.log", "private" + new string('z', 5000), default);
        Assert.DoesNotContain("private", await rig.TextAsync("stdout.log"));
        Assert.All(await rig.Store.ListAsync(rig.Context, default), a => Assert.True(a.Truncated));
    }
    [Fact]
    public async Task Symlinked_storage_or_workspace_files_never_exfiltrate_outside_content()
    {
        if (OperatingSystem.IsWindows()) return; // symlink creation needs privilege on Windows; live ACL acceptance is deferred
        using var rig = new DiagnosticsRig(); await rig.SeedAsync();
        var outside = Path.Combine(rig.DirectoryPath, "outside"); Directory.CreateDirectory(outside);
        var sentinel = Path.Combine(outside, "result.json"); await File.WriteAllTextAsync(sentinel, "{\"private\":true}");
        Directory.CreateDirectory(rig.Options.RootPath);
        Directory.CreateSymbolicLink(Path.Combine(rig.Options.RootPath, rig.Context.TenantId.ToString("N")), outside);
        await Assert.ThrowsAsync<IOException>(() => rig.Store.PutTextAsync(rig.Context, "result.json", "{}", default));
        Assert.Equal("{\"private\":true}", await File.ReadAllTextAsync(sentinel));
        Directory.Delete(Path.Combine(rig.Options.RootPath, rig.Context.TenantId.ToString("N")));
        var workspace = Path.Combine(rig.DirectoryPath, "workspace"); Directory.CreateDirectory(Path.Combine(workspace, ".ai-run"));
        File.CreateSymbolicLink(Path.Combine(workspace, ".ai-run", "result.json"), sentinel);
        await rig.Services.GetRequiredService<IRunArtifactCapture>().CaptureWorkspaceAsync(rig.Context, workspace, default);
        Assert.Empty(await rig.Store.ListAsync(rig.Context, default));
    }
    [Fact]
    public async Task Missing_file_cleanup_is_idempotent_and_removes_index_only_after_physical_deletion()
    {
        using var rig = new DiagnosticsRig(); await rig.SeedAsync();
        await rig.Store.PutTextAsync(rig.Context, "changes.patch", "patch", default);
        var file = Directory.GetFiles(rig.Options.RootPath, "changes.patch", SearchOption.AllDirectories).Single(); File.Delete(file);
        Assert.Null(await rig.Store.OpenAsync(rig.Context, "changes.patch", default));
        await rig.Store.DeleteAsync(rig.Context, "changes.patch", default); await rig.Store.DeleteAsync(rig.Context, "changes.patch", default);
        Assert.Empty(await rig.Store.ListAsync(rig.Context, default));
    }
    [Fact]
    public async Task Unsealed_files_are_not_downloadable_but_their_index_can_be_recovered_by_retention()
    {
        using var rig = new DiagnosticsRig(); await rig.SeedAsync();
        await rig.Services.GetRequiredService<RunArtifactIndex>().CreateAsync(rig.Context, "result.json", default);
        Assert.Null(await rig.Store.OpenAsync(rig.Context, "result.json", default));
        var info = Assert.Single(await rig.Store.ListAsync(rig.Context, default)); Assert.False(info.Sealed); Assert.Equal(0, info.SizeBytes);
    }
}
