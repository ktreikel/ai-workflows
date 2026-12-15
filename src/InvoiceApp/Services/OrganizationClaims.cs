using System.Security.Claims;
using InvoiceApp.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace InvoiceApp.Services;

/// <summary>
/// Lisab sisselogimise küpsisesse organisatsiooni id. Iga leht ja API võtab selle sealt –
/// kasutaja ei saa seda ise valida (nt URL-is), seega ei pääse ta teise firma andmetele.
/// </summary>
public sealed class AppClaimsFactory(UserManager<AppUser> users, IOptions<IdentityOptions> options)
    : UserClaimsPrincipalFactory<AppUser>(users, options)
{
    public const string OrganizationClaim = "org_id";

    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(AppUser user)
    {
        var identity = await base.GenerateClaimsAsync(user);
        identity.AddClaim(new Claim(OrganizationClaim, user.OrganizationId.ToString()));
        return identity;
    }
}

public static class ClaimsPrincipalExtensions
{
    public static Guid OrganizationId(this ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(AppClaimsFactory.OrganizationClaim), out var id)
            ? id
            : throw new UnauthorizedAccessException("Kasutajal pole organisatsiooni.");
}
