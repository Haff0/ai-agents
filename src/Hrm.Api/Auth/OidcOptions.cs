namespace Hrm.Api.Auth;

/// <summary>Cấu hình xác thực OIDC, tắt mặc định; ánh xạ quyền thuộc phase riêng.</summary>
public sealed class OidcOptions
{
    public const string SectionName = "Auth:Oidc";
    public const string SelectorScheme = "HrmAuthentication";

    public bool Enabled { get; set; }
    public List<OidcProviderOptions> Providers { get; set; } = [];
}

/// <summary>Một provider với ánh xạ tenant và scope tường minh; không dùng raw claim làm quyền.</summary>
public sealed class OidcProviderOptions
{
    public string Id { get; set; } = string.Empty;
    public string Authority { get; set; } = string.Empty;
    public string Audience { get; set; } = string.Empty;
    public string[] AllowedAlgorithms { get; set; } = [];
    public int ClockSkewSeconds { get; set; } = 60;
    public OidcTenantOptions Tenant { get; set; } = new();
    public List<OidcScopeMappingOptions> ScopeMappings { get; set; } = [];
}

public sealed class OidcTenantOptions
{
    public string Mode { get; set; } = "Claim";
    public string Claim { get; set; } = "hrm_tenant";
    public Guid? TenantId { get; set; }
}

public sealed class OidcScopeMappingOptions
{
    public string Claim { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string[] Scopes { get; set; } = [];
}
