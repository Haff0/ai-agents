using Hrm.Application.Abstractions.Prompts;
using Hrm.Infrastructure.Prompts;
using Hrm.Tests.Workspace;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Prompts;

public sealed class FilePromptTemplateProviderTests
{
    [Fact]
    public void LatestSelectionIsNumericAndExplicitOrConfiguredVersionWins()
    {
        using var files = new PromptTestDirectory();
        files.AddVersion(2);
        files.AddVersion(10, "VERSION-TEN");
        Assert.Equal(10, files.Provider().Get("executor", "run").Version);
        var pinned = files.Provider(new() { Active = new() { ["executor"] = 2 } });
        Assert.Equal(2, pinned.Get("executor", "run").Version);
        Assert.Equal(1, pinned.Get("executor", "run", 1).Version);
        Assert.Throws<InvalidOperationException>(() => pinned.Get("executor", "run", 3));
        Assert.Throws<InvalidOperationException>(() => pinned.Get("../", "run"));
    }

    [Fact]
    public void RunningProviderDoesNotReloadChangedFilesOrMutableConfiguration()
    {
        using var files = new PromptTestDirectory();
        var options = new PromptOptions { Active = new() { ["executor"] = 1 } };
        var provider = files.Provider(options);
        var original = provider.Get("executor", "run");
        files.AddVersion(2);
        File.WriteAllText(files.TemplateFile("executor", "run"), "broken");
        options.Active["executor"] = 2;
        Assert.Same(original, provider.Get("executor", "run"));
        Assert.Throws<InvalidOperationException>(() => files.Provider());
    }

    [Theory]
    [InlineData("missing-variable")]
    [InlineData("unknown-variable")]
    [InlineData("invalid-syntax")]
    [InlineData("bad-filename")]
    [InlineData("missing-role")]
    [InlineData("bad-inactive-version")]
    [InlineData("nested-directory")]
    public void InvalidFilesFailWithActionablePath(string failure)
    {
        using var files = new PromptTestDirectory();
        var path = files.TemplateFile("executor", "run");
        switch (failure)
        {
            case "missing-variable":
                File.WriteAllText(path, File.ReadAllText(path).Replace("{{description}}", ""));
                break;
            case "unknown-variable":
                File.AppendAllText(path, "{{unknown}}");
                break;
            case "invalid-syntax":
                File.AppendAllText(path, "{{ invalid }}");
                break;
            case "bad-filename":
                File.Move(path, path.Replace(".v1.md", ".v01.md"));
                break;
            case "missing-role":
                foreach (
                    var version in Directory.GetFiles(
                        System.IO.Path.GetDirectoryName(path)!,
                        "*.md"
                    )
                )
                    File.Delete(version);
                break;
            case "bad-inactive-version":
                files.AddVersion(2);
                File.AppendAllText(files.TemplateFile("executor", "run", 2), "{{oops}}");
                break;
            case "nested-directory":
                Directory.CreateDirectory(System.IO.Path.Combine(files.Path, "executor", "nested"));
                break;
        }
        var ex = Assert.Throws<InvalidOperationException>(() =>
            files.Provider(new() { Active = new() { ["executor"] = 1 } })
        );
        Assert.Contains("executor", ex.Message);
    }

    [Fact]
    public void MissingDirectoryFailsAndDoesNotUseEmbeddedFallback()
    {
        using var temp = new TempDir();
        Assert.Throws<InvalidOperationException>(() =>
            new FilePromptTemplateProvider(
                Options.Create(new PromptOptions { Path = temp.Sub("missing") })
            )
        );
    }

    [Fact]
    public void SymlinkCannotReadAnExternalTemplate()
    {
        if (OperatingSystem.IsWindows())
            return;
        using var files = new PromptTestDirectory();
        using var external = new TempDir();
        var source = external.Sub("outside.md");
        File.WriteAllText(source, File.ReadAllText(files.TemplateFile("executor", "run")));
        File.Delete(files.TemplateFile("executor", "run"));
        File.CreateSymbolicLink(files.TemplateFile("executor", "run"), source);
        Assert.Contains(
            "symlink",
            Assert.Throws<InvalidOperationException>(() => files.Provider()).Message
        );
    }

    [Theory]
    [InlineData("unknown-role")]
    [InlineData("context")]
    [InlineData("zero-version")]
    [InlineData("empty-tools")]
    [InlineData("planner-cli")]
    [InlineData("zero-timeout")]
    public void InvalidConfigurationIsRejected(string failure)
    {
        using var files = new PromptTestDirectory();
        var options = new PromptOptions();
        switch (failure)
        {
            case "unknown-role":
                options.Active["unknown"] = 1;
                break;
            case "context":
                options.Active["context"] = 2;
                break;
            case "zero-version":
                options.Active["executor"] = 0;
                break;
            case "empty-tools":
                options.Profiles["executor"] = new() { AllowedTools = [] };
                break;
            case "planner-cli":
                options.Profiles["planner"] = new() { Model = "model" };
                break;
            case "zero-timeout":
                options.Profiles["executor"] = new() { TimeoutSeconds = 0 };
                break;
        }
        Assert.Throws<InvalidOperationException>(() => files.Provider(options));
    }

    [Fact]
    public async Task HostFailsBeforeItsConsumerStartsWhenTemplateIsBroken()
    {
        using var files = new PromptTestDirectory();
        File.AppendAllText(files.TemplateFile("reviewer", "review"), "{{unknown}}");
        var consumer = new Consumer();
        using var host = new HostBuilder()
            .ConfigureServices(services =>
            {
                var config = new ConfigurationBuilder()
                    .AddInMemoryCollection(
                        new Dictionary<string, string?> { ["Prompts:Path"] = files.Path }
                    )
                    .Build();
                services.AddPromptTemplates(config);
                services.AddSingleton<IHostedService>(consumer);
            })
            .Build();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync());
        Assert.Contains("review.v1.md", ex.Message);
        Assert.False(consumer.Started);
    }

    private sealed class Consumer : IHostedService
    {
        public bool Started { get; private set; }

        public Task StartAsync(CancellationToken ct)
        {
            Started = true;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
    }
}
