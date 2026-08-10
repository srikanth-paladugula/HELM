using System.Security.Claims;
using DurableAgent.Contracts;
using DurableAgent.Shared.Secrets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DurableAgent.Linking;

/// <summary>Registration + endpoint mapping for the GitHub linking web-flow (spec §5, §7).</summary>
public static class LinkingEndpoints
{
    private const string OidClaim = "http://schemas.microsoft.com/identity/claims/objectidentifier";

    /// <summary>Registers the linking services (state signer, PKCE store, OAuth service).</summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same service collection for chaining.</returns>
    public static IServiceCollection AddLinking(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<StateSigner>();
        services.AddSingleton<IPkceStore, InMemoryPkceStore>();
        services.AddScoped<GitHubOAuthService>();
        return services;
    }

    /// <summary>Maps the linking routes (spec §5 / §7.1/§7.2).</summary>
    /// <param name="app">The endpoint route builder.</param>
    /// <returns>The same route builder for chaining.</returns>
    public static IEndpointRouteBuilder MapLinking(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.MapPost("/api/link/github/start", async (HttpContext ctx, GitHubOAuthService svc, CancellationToken ct) =>
        {
            var oid = GetOid(ctx.User);
            if (oid is null)
            {
                return Results.Unauthorized();
            }

            var start = await svc.StartAsync(oid, ct);
            return Results.Ok(new { authorizeUrl = start.AuthorizeUrl, state = start.State });
        }).RequireAuthorization();

        app.MapGet("/api/link/github/callback", async (string code, string state, GitHubOAuthService svc, IConfiguration config, CancellationToken ct) =>
        {
            await svc.CompleteAsync(code, state, ct);
            var redirect = config["GitHub:LinkedRedirect"] ?? "/";
            return Results.Redirect(redirect);
        }).AllowAnonymous();

        app.MapGet("/api/link/github/status", async (HttpContext ctx, ISecretProvider secrets, IConfiguration config, CancellationToken ct) =>
        {
            var oid = GetOid(ctx.User);
            if (oid is null)
            {
                return Results.Unauthorized();
            }

            var token = await secrets.GetAsync(SecretNames.GhToken(oid), ct);
            return Results.Ok(new { linked = token is not null, scopes = config[ConfigKeys.GitHubScopes] ?? "" });
        }).RequireAuthorization();

        return app;
    }

    private static string? GetOid(ClaimsPrincipal user) =>
        user.FindFirst(OidClaim)?.Value ?? user.FindFirst("oid")?.Value;
}
