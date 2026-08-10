using System.Text.Json;
using DurableAgent.Api.Security;
using DurableAgent.Contracts;
using DurableAgent.Shared.Approvals;
using DurableAgent.Shared.Cosmos;
using DurableAgent.Shared.Options;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.DurableTask.Client;
using Microsoft.Extensions.Options;
namespace DurableAgent.Api.Endpoints;

/// <summary>Durable-event ingress: approver decisions and external webhooks (spec §6.3, §6.5).</summary>
public static class EventEndpoints
{
    /// <summary>Maps the approval + webhook routes.</summary>
    /// <param name="app">The route builder.</param>
    /// <returns>The same route builder for chaining.</returns>
    public static IEndpointRouteBuilder MapEvents(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.MapPost("/api/approvals/{approvalId}", async (string approvalId, ApprovalDecisionRequest body, HttpContext ctx, DurableTaskClient dts, IApprovalTokenIssuer tokens, TimeProvider time, CancellationToken ct) =>
        {
            var claims = await tokens.VerifyAsync(body.Token, ct);
            if (claims is null)
            {
                return Results.Problem(title: "Invalid approval token", statusCode: StatusCodes.Status401Unauthorized, type: "https://errors.agent/invalid-approval-token");
            }

            var oid = ctx.User.Oid();
            if (oid is null || !string.Equals(oid, claims.ApproverOid, StringComparison.Ordinal))
            {
                return Results.Problem(title: "Forbidden", detail: "You are not the designated approver.", statusCode: StatusCodes.Status403Forbidden, type: "https://errors.agent/forbidden");
            }

            await dts.RaiseEventAsync(claims.ConversationId, "approval-" + claims.ApprovalId, new ApprovalDecision(body.Approved, oid, body.Comment, time.GetUtcNow()), ct);
            return Results.Ok(new OpResult(true, null, null));
        }).RequireAuthorization();

        // Webhook ingress is NOT Entra-authenticated; authenticity is the HMAC signature (§6.5).
        // Per-source rate limiting and circuit-breaking are applied before and after HMAC verification.
        app.MapPost("/api/webhooks/{source}", async (
            string source,
            HttpContext ctx,
            WebhookVerifier verifier,
            DurableTaskClient dts,
            IWebhookNonceStore nonces,
            IConversationStore conversations,
            WebhookCircuitBreaker circuitBreaker,
            IOptionsMonitor<RateLimitOptions> rateLimitOpts,
            CancellationToken ct) =>
        {
            // ── 1. Per-source rate limit (before HMAC to minimise CPU waste on floods) ───────────
            var opts = rateLimitOpts.CurrentValue;
            if (!circuitBreaker.TryAcquire(source, opts))
            {
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }

            var body = await ReadBodyAsync(ctx.Request, opts.MaxWebhookBodyBytes, ct);
            if (body is null)
            {
                return Results.StatusCode(StatusCodes.Status413RequestEntityTooLarge);
            }
            var signature = ctx.Request.Headers["X-Signature"].ToString();
            var timestamp = ctx.Request.Headers["X-Timestamp"].ToString();

            // ── 2. HMAC verification + timestamp window (§6.5) ───────────────────────────────────
            if (!await verifier.VerifyAsync(source, signature, timestamp, body, ct))
            {
                // Record auth failure so the circuit breaker can trip a compromised source.
                circuitBreaker.RecordFailure(source, opts);
                return Results.StatusCode(StatusCodes.Status401Unauthorized);
            }

            // ── 3. Durable nonce check (§F3) — Cosmos-backed, survives restarts ──────────────────
            var deliveryId = ctx.Request.Headers["X-Delivery-Id"].ToString();
            if (!string.IsNullOrEmpty(deliveryId))
            {
                var nonceWindow = TimeSpan.FromSeconds(opts.WebhookWindowSeconds * 2);
                if (!await nonces.TryRecordAsync(source, deliveryId, nonceWindow, ct))
                {
                    return Results.Accepted(value: new { received = true, duplicate = true });
                }
            }

            if (!TryMap(body, out var conversationId, out var eventName, out var payload))
            {
                return Results.Accepted(value: new { received = true });
            }

            // ── 4. Source authorization — verify this source is allowed on the target conversation (§F8) ──
            var conv = await conversations.GetByIdAsync(conversationId, ct);
            if (conv is null)
            {
                // Unknown conversation — silently accept to avoid disclosing existence.
                return Results.Accepted(value: new { received = true });
            }

            var allowed = conv.AllowedWebhookSources;
            if (allowed is null || allowed.Count == 0 || !allowed.Contains(source, StringComparer.OrdinalIgnoreCase))
            {
                // Source not authorised for this conversation.
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            // ── 5. Fast-ack — raise the durable event and return immediately ─────────────────────
            await dts.RaiseEventAsync(conversationId, eventName, payload, ct);
            return Results.Accepted(value: new { received = true });
        }).AllowAnonymous();

        return app;
    }

    private static async Task<byte[]?> ReadBodyAsync(HttpRequest request, int maxBytes, CancellationToken ct)
    {
        // Reject oversized payloads before reading into memory (§Q6, unauthenticated endpoint).
        if (request.ContentLength > maxBytes)
        {
            return null;
        }

        using var ms = new MemoryStream();
        await request.Body.CopyToAsync(ms, ct);

        if (ms.Length > maxBytes)
        {
            return null; // Chunked body exceeded limit after reading.
        }

        return ms.ToArray();
    }

    private static bool TryMap(byte[] body, out string conversationId, out string eventName, out JsonElement payload)
    {
        conversationId = "";
        eventName = "";
        payload = default;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("conversationId", out var cid) || cid.ValueKind != JsonValueKind.String ||
                !root.TryGetProperty("eventName", out var en) || en.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            conversationId = cid.GetString()!;
            eventName = en.GetString()!;
            payload = root.TryGetProperty("payload", out var p) ? p.Clone() : root.Clone();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
