using System.Text;
using System.Text.Json;
using Hrm.Application.Abstractions.Diagnostics;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Tests.Diagnostics;

public sealed class TranscriptWriterTests
{
    [Fact]
    public async Task Append_flush_and_cursor_pages_have_contiguous_sequences_and_a_sealed_hash()
    {
        using var rig = new DiagnosticsRig(); await rig.SeedAsync();
        await using var session = await rig.Writer.StartAsync(rig.Context, default); Assert.NotNull(session);
        for (var i = 0; i < 20; i++) Assert.True(session.Append(i == 0 ? "prompt" : "stdout", "event " + i));
        await session.CompleteAsync("completed");
        var one = await rig.Writer.ReadAsync(rig.Context, 0, 7, default); var two = await rig.Writer.ReadAsync(rig.Context, one.NextSeq, 200, default);
        Assert.Equal(7, one.Items.Count); Assert.True(one.HasMore); Assert.False(two.HasMore); Assert.True(two.Sealed);
        Assert.Equal(Enumerable.Range(1, 21).Select(i => (long)i), one.Items.Concat(two.Items).Select(e => e.Seq));
        Assert.Equal("completed", two.Items[^1].Text);
        var metadata = Assert.Single(await rig.Store.ListAsync(rig.Context, default));
        var text = await rig.TextAsync("transcript.jsonl");
        Assert.Equal(Encoding.UTF8.GetByteCount(text), metadata.SizeBytes);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant(), metadata.Sha256);
        Assert.Null(await rig.Writer.StartAsync(rig.Context, default)); // never overwrite an existing transcript
    }
    [Fact]
    public async Task Checkpoint_is_visible_while_session_is_still_running()
    {
        using var rig = new DiagnosticsRig(); await rig.SeedAsync();
        await using var session = await rig.Writer.StartAsync(rig.Context, default); session!.Append("status", "starting");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        TranscriptPage page;
        do { await Task.Delay(30, deadline.Token); page = await rig.Writer.ReadAsync(rig.Context, 0, 20, deadline.Token); } while (page.Items.Count == 0);
        Assert.False(page.Sealed); Assert.Equal("starting", page.Items[0].Text); await session.CompleteAsync("completed");
    }
    [Fact]
    public async Task Redaction_precedes_UTF8_middle_truncation_and_JSON_escaping()
    {
        using var rig = new DiagnosticsRig(o => o.MaxEventBytes = 512); await rig.SeedAsync();
        var secret = "sk-" + new string('a', 35); var context = rig.Context with { SensitiveValues = ["unusual-private-value"] };
        await using var session = await rig.Writer.StartAsync(context, default);
        session!.Append("prompt", secret + " unusual-private-value " + string.Concat(Enumerable.Repeat("🙂", 1000)) + " tail");
        session.Append("stdout", "{\"data\":\"\\u0073k-" + new string('a', 35) + "\"}");
        await session.CompleteAsync("completed");
        var text = await rig.TextAsync("transcript.jsonl");
        Assert.DoesNotContain(secret, text); Assert.DoesNotContain("unusual-private-value", text);
        Assert.DoesNotContain("\\u0073k-", text); Assert.Contains("truncated", text);
        var page = await rig.Writer.ReadAsync(rig.Context, 0, 20, default);
        Assert.True(page.Truncated); Assert.All(page.Items, e => Assert.True(Encoding.UTF8.GetByteCount(e.Text) <= 512));
        Assert.All(page.Items, e => Assert.DoesNotContain('�', e.Text));
    }
    [Fact]
    public async Task Structured_JSONL_output_keeps_all_records_after_redacting_decoded_values()
    {
        using var rig = new DiagnosticsRig(); await rig.SeedAsync();
        await using var session = await rig.Writer.StartAsync(rig.Context, default);
        session!.Append("stdout", "{\"event\":\"one\",\"text\":\"first\"}\n{\"event\":\"two\",\"text\":\"Bearer " + new string('z', 30) + "\"}\n");
        await session.CompleteAsync("completed");
        var page = await rig.Writer.ReadAsync(rig.Context, 0, 20, default);
        var output = Assert.Single(page.Items.Where(e => e.Kind == "stdout")).Text;
        Assert.Contains("first", output); Assert.Contains("two", output); Assert.DoesNotContain(new string('z', 30), output);
        Assert.False(page.Truncated);
    }
    [Fact]
    public async Task Append_does_not_wait_for_background_redaction_or_storage()
    {
        using var rig = new DiagnosticsRig(); await rig.SeedAsync();
        using var release = new ManualResetEventSlim(); var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var redactor = new BlockingRedactor(entered, release);
        var writer = new Hrm.Infrastructure.Diagnostics.FileRunTranscriptWriter(
            rig.Services.GetRequiredService<Hrm.Infrastructure.Diagnostics.FileArtifactStore>(),
            rig.Services.GetRequiredService<Hrm.Infrastructure.Diagnostics.RunArtifactIndex>(),
            new Hrm.Infrastructure.Diagnostics.SafeRunText(redactor, rig.Options), rig.Options, rig.Time,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Hrm.Infrastructure.Diagnostics.FileRunTranscriptWriter>.Instance);
        await using var session = await writer.StartAsync(rig.Context, default);
        var append = Task.Run(() => session!.Append("stdout", "slow-redaction-event"));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(await append.WaitAsync(TimeSpan.FromSeconds(2)));
        }
        finally { release.Set(); }
        await session!.CompleteAsync("completed");
    }
    private sealed class BlockingRedactor(TaskCompletionSource entered, ManualResetEventSlim release) : Hrm.Application.Abstractions.Security.IOutputRedactor
    {
        public string Redact(string? text) { entered.TrySetResult(); release.Wait(TimeSpan.FromSeconds(10)); return text ?? ""; }
    }
    [Fact]
    public async Task Storage_and_buffer_caps_emit_a_terminal_marker_without_sequence_gaps()
    {
        using var rig = new DiagnosticsRig(o => { o.MaxEventBytes = 512; o.MaxTranscriptBytes = 2048; o.BufferEvents = 8; }); await rig.SeedAsync();
        await using var session = await rig.Writer.StartAsync(rig.Context, default);
        Parallel.For(0, 500, _ => session!.Append("stdout", new string('x', 400)));
        await session!.CompleteAsync("failed");
        var text = await rig.TextAsync("transcript.jsonl"); Assert.True(Encoding.UTF8.GetByteCount(text) <= 2048);
        var page = await rig.Writer.ReadAsync(rig.Context, 0, 200, default);
        Assert.True(page.Truncated); Assert.Equal("failed", page.Items[^1].Text);
        Assert.Equal(Enumerable.Range(1, page.Items.Count).Select(i => (long)i), page.Items.Select(e => e.Seq));
        Assert.Contains(page.Items, e => e.Text.Contains("truncated", StringComparison.Ordinal));
    }
    [Theory]
    [InlineData(-1, 10)]
    [InlineData(0, 0)]
    [InlineData(0, 201)]
    public async Task Reader_rejects_unbounded_or_negative_cursors(long after, int take)
    {
        using var rig = new DiagnosticsRig(); await Assert.ThrowsAsync<ArgumentException>(() => rig.Writer.ReadAsync(rig.Context, after, take, default));
    }
    [Fact]
    public async Task Foreign_context_cannot_create_or_read_another_tenants_index()
    {
        using var rig = new DiagnosticsRig(); await rig.SeedAsync();
        await using var session = await rig.Writer.StartAsync(rig.Context, default); session!.Append("prompt", "private"); await session.CompleteAsync("completed");
        var foreign = rig.Context with { TenantId = Guid.NewGuid() };
        Assert.Null(await rig.Writer.StartAsync(foreign, default));
        Assert.Empty(await rig.Store.ListAsync(foreign, default));
        Assert.Empty(await rig.Writer.ReadAsync(foreign, 0, 10, default).ContinueWith(t => t.Result.Items));
        Assert.Equal(0, await rig.DbAsync(db => db.RunArtifacts.CountAsync(), foreign.TenantId));
    }
    [Fact]
    public async Task Nonexistent_or_mismatched_run_cannot_create_a_storage_index()
    {
        using var rig = new DiagnosticsRig(); await rig.SeedAsync();
        Assert.Null(await rig.Writer.StartAsync(rig.Context with { WorkRequestId = Guid.NewGuid() }, default));
        Assert.False(await rig.Store.PutTextAsync(rig.Context with { ProjectId = Guid.NewGuid() }, "result.json", "{}", default));
        Assert.Equal(0, await rig.DbAsync(db => db.RunArtifacts.CountAsync()));
    }
}
