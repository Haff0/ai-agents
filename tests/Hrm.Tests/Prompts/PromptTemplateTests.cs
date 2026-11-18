using Hrm.Application.Abstractions.Prompts;
using Hrm.Application.Features.Prompts;

namespace Hrm.Tests.Prompts;

public sealed class PromptTemplateTests
{
    [Fact]
    public void SubstitutionIsSinglePassAndTreatsValuesAsLiteralText()
    {
        var template = new PromptTemplate(
            "executor/run",
            3,
            "Hello {{name}}! {{name}} {{{{literal}}}}"
        );
        var output = new PromptRenderer().Render(
            template,
            new Dictionary<string, string> { ["name"] = "{{other}} $1 <xml>" }
        );
        Assert.Equal("Hello {{other}} $1 <xml>! {{other}} $1 <xml> {{literal}}", output);
        Assert.Equal(new[] { "name" }, template.RequiredVariables);
    }

    [Theory]
    [InlineData("{{bad-name}}")]
    [InlineData("{{ Name }}")]
    [InlineData("{{Name}}")]
    [InlineData("{{}}")]
    [InlineData("{{unfinished")]
    [InlineData("stray}}")]
    public void MalformedVariablesFailBeforeRendering(string body) =>
        Assert.Throws<ArgumentException>(() => new PromptTemplate("executor/run", 1, body));

    [Theory]
    [InlineData("../escape", 1)]
    [InlineData("executor/../../escape", 1)]
    [InlineData("Executor/run", 1)]
    [InlineData("executor/run\n", 1)]
    [InlineData("executor/run", 0)]
    [InlineData("executor/run", -1)]
    public void InvalidIdentityOrVersionIsRejected(string id, int version) =>
        Assert.ThrowsAny<ArgumentException>(() => new PromptTemplate(id, version, "text"));

    [Theory]
    [InlineData(false, false, "missing [name]")]
    [InlineData(true, true, "unexpected [extra]")]
    [InlineData(false, true, "missing [name]; unexpected [extra]")]
    public void MissingAndExtraValuesAreReportedWithoutLoggingTheirContent(
        bool hasName,
        bool hasExtra,
        string error
    )
    {
        var values = new Dictionary<string, string>();
        if (hasName)
            values["name"] = "sensitive-value";
        if (hasExtra)
            values["extra"] = "sensitive-value";
        var ex = Assert.Throws<ArgumentException>(() =>
            new PromptRenderer().Render(new("executor/run", 1, "{{name}}"), values)
        );
        Assert.Contains(error, ex.Message);
        Assert.DoesNotContain("sensitive-value", ex.Message);
    }

    [Fact]
    public void ConstantTemplateAndRepeatedVariableAreSupported()
    {
        var renderer = new PromptRenderer();
        Assert.Equal(
            "{}",
            renderer.Render(new("executor/run", 1, "{}"), new Dictionary<string, string>())
        );
        Assert.Equal(
            "okok",
            renderer.Render(
                new("executor/run", 1, "{{x}}{{x}}"),
                new Dictionary<string, string> { ["x"] = "ok" }
            )
        );
    }
}
