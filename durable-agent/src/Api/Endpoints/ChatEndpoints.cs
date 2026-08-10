using DurableAgent.Api.Security;
using DurableAgent.Api.Streaming;
using DurableAgent.Contracts;
using DurableAgent.Shared.Options;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.DurableTask;
using Microsoft.DurableTask.Client;
using Microsoft.Extensions.Options;

namespace DurableAgent.Api.Endpoints;

/// <summary>Chat delivery, steering, and cancellation routes (spec §5, §6.3, §11.12).</summary>
public static class ChatEndpoints
{
    private static readonly string OrchestratorName = "AgentOrchestrator_" + OrchestratorVersions.Current;

    /// <summary>Maps the chat routes.</summary>
    /// <param name="app">The route builder.</param>
    /// <returns>The same route builder for chaining.</returns>
    public static IEndpointRouteBuilder MapChat(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.MapPost("/api/chat", async (ChatRequest body, HttpContext ctx, DurableTaskClient dts, OwnershipService own, TimeProvider time, IOptionsMonitor<RateLimitOptions> rateLimits, CancellationToken ct) =>
        {
            var oid = ctx.User.Oid();
            if (oid is null)
            {
                return Results.Unauthorized();
            }

            // Input size guard (§F1): reject messages that exceed the configured maximum before
            // they reach the worker or payload store.
            var maxBytes = rateLimits.CurrentValue.MaxMessageSizeBytes;
            if (System.Text.Encoding.UTF8.GetByteCount(body.Message) > maxBytes)
            {
                return Results.Problem(
                    title: "Message Too Large",
                    detail: $"Message body exceeds the {maxBytes}-byte limit.",
                    statusCode: StatusCodes.Status413RequestEntityTooLarge,
                    type: "https://errors.agent/message-too-large");
            }

            if (await own.GetOwnedAsync(oid, body.ConversationId, ct) is null)
            {
                return ConversationEndpoints.Forbidden(body.ConversationId);
            }

            // Resume (C7): a TTL-terminal instance transparently restarts under the same handle (§5).
            var meta = await dts.GetInstanceAsync(body.ConversationId, ct);
            if (meta is null || IsTerminal(meta.RuntimeStatus))
            {
                await dts.ScheduleNewOrchestrationInstanceAsync(
                    OrchestratorName,
                    new AgentInput(body.ConversationId, oid, OrchestratorVersions.Current),
                    new StartOrchestrationOptions { InstanceId = body.ConversationId },
                    ct);
            }

            await dts.RaiseEventAsync(body.ConversationId, "user-message", new UserMessage(body.Message, body.ClientMsgId, time.GetUtcNow()), ct);
            return Results.Accepted($"/api/conversations/{body.ConversationId}", new { conversationId = body.ConversationId, status = "delivered" });
        }).RequireAuthorization();

        app.MapPost("/api/conversations/{id}/steer", async (string id, SteerRequest body, HttpContext ctx, OwnershipService own, IWebPubSubPublisher pubsub, CancellationToken ct) =>
        {
            var oid = ctx.User.Oid();
            if (oid is null)
            {
                return Results.Unauthorized();
            }

            if (await own.GetOwnedAsync(oid, id, ct) is null)
            {
                return ConversationEndpoints.Forbidden(id);
            }

            // Steering reaches the in-flight activity via the control side-channel, not DTS (§11.12).
            await pubsub.PublishToGroupAsync($"ctrl:{id}", $$"""{"type":"steer","message":{{System.Text.Json.JsonSerializer.Serialize(body.Message)}}}""", ct);
            return Results.Accepted($"/api/conversations/{id}", new OpResult(true, null, null));
        }).RequireAuthorization();

        app.MapPost("/api/conversations/{id}/cancel", async (string id, CancelRequest? body, HttpContext ctx, OwnershipService own, IWebPubSubPublisher pubsub, DurableTaskClient dts, CancellationToken ct) =>
        {
            var oid = ctx.User.Oid();
            if (oid is null)
            {
                return Results.Unauthorized();
            }

            if (await own.GetOwnedAsync(oid, id, ct) is null)
            {
                return ConversationEndpoints.Forbidden(id);
            }

            if (string.Equals(body?.Scope, "conversation", StringComparison.OrdinalIgnoreCase))
            {
                await dts.TerminateInstanceAsync(id, ct);
            }
            else
            {
                await pubsub.PublishToGroupAsync($"ctrl:{id}", """{"type":"cancel"}""", ct);
            }

            return Results.Accepted($"/api/conversations/{id}", new OpResult(true, null, null));
        }).RequireAuthorization();

        return app;
    }

    private static bool IsTerminal(OrchestrationRuntimeStatus status) =>
        status is OrchestrationRuntimeStatus.Completed
            or OrchestrationRuntimeStatus.Failed
            or OrchestrationRuntimeStatus.Terminated;
}
