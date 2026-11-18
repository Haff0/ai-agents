using Hrm.Domain.Common;

namespace Hrm.Domain.Tenancy;

public sealed class Tenant : AggregateRoot<Guid>
{
    public const int MaxNameLength = 200;

    public string Name { get; private set; } = string.Empty;
    public DateTime CreatedUtc { get; private set; } = DateTime.UtcNow;

    private Tenant() { }

    public static Tenant Create(Guid id, string name)
    {
        if (id == Guid.Empty)
            throw new ArgumentException("Tenant id must not be empty.", nameof(id));
        return new Tenant
        {
            Id = id,
            Name = NormalizeName(name),
            CreatedUtc = DateTime.UtcNow,
        };
    }

    internal static string NormalizeName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Name is required.", nameof(name));
        name = name.Trim();
        if (name.Length > MaxNameLength)
            throw new ArgumentException(
                $"Name must be at most {MaxNameLength} characters.",
                nameof(name)
            );
        return name;
    }
}
