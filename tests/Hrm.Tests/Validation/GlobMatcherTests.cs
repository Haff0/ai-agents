using Hrm.Infrastructure.Validation;

namespace Hrm.Tests.Validation;

public class GlobMatcherTests
{
    [Theory]
    [InlineData("src/**", "src/a.cs", true)]
    [InlineData("src/**", "src/x/y/a.cs", true)]
    [InlineData("src/**", "other/a.cs", false)]
    [InlineData("src/*.cs", "src/a.cs", true)]
    [InlineData("src/*.cs", "src/x/a.cs", false)]
    [InlineData("**/*.cs", "a.cs", true)]
    [InlineData("**/*.cs", "x/y/a.cs", true)]
    [InlineData("**/*.cs", "x/a.txt", false)]
    [InlineData("src/", "src/a/b.cs", true)]
    [InlineData("README.md", "README.md", true)]
    [InlineData("README.md", "docs/README.md", false)]
    [InlineData("a?.cs", "ab.cs", true)]
    [InlineData("a?.cs", "a/.cs", false)]
    [InlineData("src/a.cs", "src/aXcs", false)]
    [InlineData("src/**", "src\\a.cs", true)]
    public void IsMatch(string pattern, string path, bool expected) =>
        Assert.Equal(expected, GlobMatcher.IsMatch(pattern, path));

    [Fact]
    public void IsMatchAny_UsesAnyPattern()
    {
        Assert.True(GlobMatcher.IsMatchAny(new[] { "a/**", "b/**" }, "b/x"));
        Assert.False(GlobMatcher.IsMatchAny(new[] { "a/**" }, "b/x"));
        Assert.False(GlobMatcher.IsMatchAny(Array.Empty<string>(), "b/x"));
    }
}
