using DurableAgent.Api.Gdpr;
using DurableAgent.Api.Security;
using DurableAgent.Api.Streaming;
using DurableAgent.Contracts;
using DurableAgent.Shared.Cosmos;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.DurableTask;
using Microsoft.DurableTask.Client;

namespace DurableAgent.Api.Endpoints;

/// <summary>Conversation lifecycle + management routes (spec §5, §5.1, §6.3, §6.4).</summary>
public static class ConversationEndpoints
{
    private static readonly string OrchestratorName = "AgentOrchestrator_" + OrchestratorVersions.Current;

    /// <summary>Maps the conversation routes.</summary>
    /// <param name="app">The route builder.</param>
    /// <returns>The same route builder for chaining.</returns>
    public static IEndpointRouteBuilder MapConversations(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.MapPost("/api/conversations", async (HttpContext ctx, DurableTaskClient dts, IConversationStore store, TimeProvider time, CancellationToken ct) =>
        {
            var oid = ctx.User.Oid();
            if (oid is null)
            {
                return Results.Unauthorized();
            }

            var conversationId = "conv-" + Guid.NewGuid().ToString("N");
            var now = time.GetUtcNow();
            await store.UpsertAsync(new ConversationSummary(conversationId, oid, null, "active", now, now, 0), ct);
            await dts.ScheduleNewOrchestrationInstanceAsync(
                OrchestratorName,
                new AgentInput(conversationId, oid, OrchestratorVersions.Current),
                new StartOrchestrationOptions { InstanceId = conversationId },
                ct);
            return Results.Created($"/api/conversations/{conversationId}", new { conversationId });
        }).RequireAuthorization();

        app.MapGet("/api/conversations", async (HttpContext ctx, IConversationStore store, string? cursor, int? limit, CancellationToken ct) =>
        {
            var oid = ctx.User.Oid();
            if (oid is null)
            {
                return Results.Unauthorized();
            }

            var page = await store.ListAsync(oid, cursor, Math.Clamp(limit ?? 50, 1, 200), ct);
            return Results.Ok(new { items = page.Items, cursor = page.Cursor });
        }).RequireAuthorization();

        app.MapGet("/api/conversations/{id}", async (string id, HttpContext ctx, OwnershipService own, DurableTaskClient dts, CancellationToken ct) =>
        {
            var oid = ctx.User.Oid();
            if (oid is null)
            {
                return Results.Unauthorized();
            }

            var conv = await own.GetOwnedAsync(oid, id, ct);
            if (conv is null)
            {
                return Forbidden(id);
            }

            var meta = await dts.GetInstanceAsync(id, getInputsAndOutputs: false, ct);
            return Results.Ok(new { status = conv.Status, lastTurnSummary = (string?)null, awaiting = meta?.RuntimeStatus.ToString() });
        }).RequireAuthorization();

        app.MapGet("/api/conversations/{id}/messages", async (string id, HttpContext ctx, OwnershipService own, ITranscriptStore transcript, string? cursor, int? limit, CancellationToken ct) =>
        {
            var oid = ctx.User.Oid();
            if (oid is null)
            {
                return Results.Unauthorized();
            }

            if (await own.GetOwnedAsync(oid, id, ct) is null)
            {
                return Forbidden(id);
            }

            var page = await transcript.ReadAsync(id, cursor, Math.Clamp(limit ?? 50, 1, 200), ct);
            return Results.Ok(new { messages = page.Items, cursor = page.Cursor });
        }).RequireAuthorization();

        app.MapGet("/api/conversations/{id}/progress", async (string id, HttpContext ctx, OwnershipService own, IProgressStore progress, long? afterSeq, CancellationToken ct) =>
        {
            var oid = ctx.User.Oid();
            if (oid is null)
            {
                return Results.Unauthorized();
            }

            if (await own.GetOwnedAsync(oid, id, ct) is null)
            {
                return Forbidden(id);
            }

            // Intra-turn activity feed (§13.2): the client tails by `afterSeq` to fetch only-new events.
            var events = await progress.ListAsync(id, afterSeq ?? 0, ct);
            var maxSeq = events.Count > 0 ? events[^1].Seq : (afterSeq ?? 0);
            return Results.Ok(new { events, cursor = maxSeq });
        }).RequireAuthorization();

        app.MapPatch("/api/conversations/{id}", async (string id, RenameRequest body, HttpContext ctx, OwnershipService own, IConversationStore store, CancellationToken ct) =>
        {
            var oid = ctx.User.Oid();
            if (oid is null)
            {
                return Results.Unauthorized();
            }

            var conv = await own.GetOwnedAsync(oid, id, ct);
            if (conv is null)
            {
                return Forbidden(id);
            }

            await store.UpsertAsync(conv with { Title = body.Title }, ct);
            return Results.Ok(new OpResult(true, null, null));
        }).RequireAuthorization();

        app.MapDelete("/api/conversations/{id}", async (string id, [FromBody] DeleteRequest? body, HttpContext ctx, OwnershipService own, IConversationStore store, ITranscriptStore transcript, DurableTaskClient dts, GdprPurgeService purge, CancellationToken ct) =>
        {
            var oid = ctx.User.Oid();
            if (oid is null)
            {
                return Results.Unauthorized();
            }

            var conv = await own.GetOwnedAsync(oid, id, ct);
            if (conv is null)
            {
                return Forbidden(id);
            }

            // GDPR hard-purge escalation (13c): terminate + remove transcript, conversation doc,
            // and telemetry in one idempotent operation.
            if (body?.Purge == true)
            {
                var purgeId = await purge.PurgeAsync(oid, id, ct);
                return Results.Accepted($"/api/conversations/{id}", new OpResult(true, null, $"purged:{purgeId}"));
            }

            // Idempotent soft-delete: terminate (if live), remove transcript + conversation doc.
            var instance = await dts.GetInstanceAsync(id, getInputsAndOutputs: false, ct);
            if (instance is not null && !IsTerminal(instance.RuntimeStatus))
            {
                try
                {
                    await dts.TerminateInstanceAsync(id, ct);
                }
                catch (InvalidOperationException)
                {
                    // Instance reached a terminal state after the metadata check.
                }
            }

            await transcript.DeleteConversationAsync(id, ct);
            await store.DeleteAsync(oid, id, ct);
            return Results.Accepted($"/api/conversations/{id}", new OpResult(true, null, null));
        }).RequireAuthorization();

        app.MapGet("/api/conversations/{id}/negotiate", async (string id, HttpContext ctx, OwnershipService own, IWebPubSubPublisher pubsub, CancellationToken ct) =>
        {
            var oid = ctx.User.Oid();
            if (oid is null)
            {
                return Results.Unauthorized();
            }

            if (await own.GetOwnedAsync(oid, id, ct) is null)
            {
                return Forbidden(id);
            }

            var access = await pubsub.NegotiateAsync(id, ct);
            return Results.Ok(new { url = access.Url });
        }).RequireAuthorization();

        return app;
    }

    private static bool IsTerminal(OrchestrationRuntimeStatus status) =>
        status is OrchestrationRuntimeStatus.Completed
            or OrchestrationRuntimeStatus.Failed
            or OrchestrationRuntimeStatus.Terminated;

    internal static IResult Forbidden(string conversationId) =>
        Results.Problem(
            title: "Forbidden",
            detail: "You do not own this conversation.",
            statusCode: StatusCodes.Status403Forbidden,
            type: "https://errors.agent/forbidden",
            extensions: new Dictionary<string, object?> { ["conversationId"] = conversationId });
}
