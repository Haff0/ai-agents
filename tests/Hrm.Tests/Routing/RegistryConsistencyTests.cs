using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Routing;

namespace Hrm.Tests.Routing;

/// <summary>Giữ director/model-registry.md (bản mô tả) khớp với mặc định trong RoutingOptions (bản chạy).</summary>
public class RegistryConsistencyTests
{
    private static string RegistryText() =>
        File.ReadAllText(Path.Combine(RepoRoot.Path(), "director", "model-registry.md"));

    [Fact]
    public void TierTable_MatchesDefaultModelAndCli()
    {
        var text = RegistryText();
        var defaults = new RoutingOptions().Tiers;

        var rows = Regex.Matches(
            text,
            @"^\|\s*(T[0-4])\s*\|[^|]*\|[^|]*\|\s*`([^`]+)`\s*\|\s*`([^`]+)`",
            RegexOptions.Multiline
        );
        Assert.Equal(5, rows.Count);
        foreach (Match row in rows)
        {
            var tier = Enum.Parse<ModelTier>(row.Groups[1].Value);
            Assert.Equal(row.Groups[2].Value, defaults[tier].Model);
            Assert.Equal(row.Groups[3].Value, defaults[tier].Cli);
        }
    }

    [Fact]
    public void BudgetLine_MatchesDefaultTimeouts()
    {
        var text = RegistryText();
        var defaults = new RoutingOptions().Tiers;

        var matches = Regex.Matches(text, @"T([1-4])\s+(\d+)\s+phút");
        Assert.Equal(4, matches.Count);
        foreach (Match m in matches)
        {
            var tier = (ModelTier)int.Parse(m.Groups[1].Value);
            Assert.Equal(int.Parse(m.Groups[2].Value), defaults[tier].TimeoutMinutes);
        }
    }

    [Fact]
    public void DefaultSensitivePatterns_CoverRegistryHardRules()
    {
        var patterns = new RoutingOptions().SensitivePatterns;
        foreach (
            var required in new[]
            {
                "auth",
                "secret",
                "migration",
                "payment",
                ".github",
                "docker-compose",
            }
        )
            Assert.Contains(required, patterns);
    }
}
