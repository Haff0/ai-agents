using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using Hrm.Api.Auth;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Persistence;
using Hrm.Tests.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;

namespace Hrm.Tests.Tenancy;

/// <summary>Đi qua JWT handler, mapper, tenant middleware và EF filter thật; không phải nghiệm thu RLS PostgreSQL.</summary>
public sealed class OidcCrossTenantApiTests
{
    [Fact]
    public async Task MappedBearerCannotReadOtherTenantsProjectEvenWithRawTenantClaimAndGoodKey()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "tenant-mapping" };
        var database = Guid.NewGuid().ToString();
        await using var host = await OidcBearerTests.AuthHost.StartAsync(
            key,
            configuration: OidcClaimMappingTests.MappingConfiguration(),
            configureServices: builder =>
                builder.Services.AddDbContext<AppDbContext>(db => db.UseInMemoryDatabase(database)),
            configureEndpoints: app =>
                app.MapGet(
                        "/tenant-projects/{id:guid}",
                        async (Guid id, AppDbContext db) =>
                        {
                            var project = await db.Projects.SingleOrDefaultAsync(p => p.Id == id);
                            return project is null
                                ? Results.NotFound()
                                : Results.Ok(new { project.Id });
                        }
                    )
                    .RequireAuthorization(Scopes.ProjectRead)
        );
        var tenantB = Guid.NewGuid();
        var projectA = Guid.NewGuid();
        var projectB = Guid.NewGuid();
        using (var scope = host.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetSystem();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Projects.AddRange(
                Project.Create(projectA, OidcClaimMappingTests.TenantA, "A"),
                Project.Create(projectB, tenantB, "B")
            );
            await db.SaveChangesAsync();
        }
        var claims = OidcClaimMappingTests.Claims();
        claims.Add(new Claim("tenant_id", tenantB.ToString()));
        var token = OidcClaimMappingTests.Token(key, claims);
        using var own = await host.SendAsync("/tenant-projects/" + projectA, token);
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        using var other = await host.SendAsync(
            "/tenant-projects/" + projectB,
            token,
            includeApiKey: true
        );
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        var noTenant = OidcClaimMappingTests.Claims();
        noTenant.RemoveAll(c => c.Type == "hrm_tenant");
        using var missing = await host.SendAsync(
            "/tenant-projects/" + projectA,
            OidcClaimMappingTests.Token(key, noTenant)
        );
        Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);
    }
}
