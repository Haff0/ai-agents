namespace Hrm.Tests.Integration;

/// <summary>
/// Fact cần hạ tầng thật. Tự gắn Trait Category=Integration (để CI lọc) và tự Skip khi thiếu biến môi trường
/// tương ứng, nên `dotnet test` cục bộ không cần Postgres/RabbitMQ vẫn xanh.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
[Xunit.Sdk.TraitDiscoverer("Hrm.Tests.Integration.IntegrationTraitDiscoverer", "Hrm.Tests")]
public sealed class IntegrationFactAttribute : FactAttribute, Xunit.Sdk.ITraitAttribute
{
    public IntegrationFactAttribute(params string[] requiredEnv)
    {
        var missing = requiredEnv
            .Where(v => string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(v)))
            .ToArray();
        if (missing.Length > 0)
            Skip = $"Bỏ qua test tích hợp: thiếu biến môi trường {string.Join(", ", missing)}";
    }
}

public sealed class IntegrationTraitDiscoverer : Xunit.Sdk.ITraitDiscoverer
{
    public IEnumerable<KeyValuePair<string, string>> GetTraits(
        Xunit.Abstractions.IAttributeInfo traitAttribute
    )
    {
        yield return new KeyValuePair<string, string>("Category", "Integration");
    }
}
