using System.Security.Claims;

namespace DurableAgent.Api.Security;

/// <summary>Helpers for reading the caller's identity from the Entra token (spec §6.2).</summary>
public static class ApiClaims
{
    private const string OidClaim = "http://schemas.microsoft.com/identity/claims/objectidentifier";

    /// <summary>Extracts the Entra object id (<c>oid</c>) from the principal.</summary>
    /// <param name="user">The authenticated principal.</param>
    /// <returns>The object id, or <see langword="null"/> if absent.</returns>
    public static string? Oid(this ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return user.FindFirst(OidClaim)?.Value ?? user.FindFirst("oid")?.Value;
    }
}
