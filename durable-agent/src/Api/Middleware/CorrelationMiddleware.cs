using DurableAgent.Api.Security;
using DurableAgent.Shared.Correlation;
using Microsoft.AspNetCore.Http;

namespace DurableAgent.Api.Middleware;

/// <summary>
/// Seeds the ambient <see cref="CorrelationContext"/> from the request (spec §3.4, §15.1): the
/// conversation id from the route and the caller's <c>oid</c> from the token, so every span/log/metric
/// emitted while handling the request carries the mandatory correlation dimensions.
/// </summary>
public sealed class CorrelationMiddleware : IMiddleware
{
    /// <inheritdoc />
    public Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        var conversationId = context.Request.RouteValues.TryGetValue("id", out var id) ? id?.ToString() : null;
        CorrelationContext.Set(new CorrelationScope
        {
            ConversationId = conversationId,
            InstanceId = conversationId,
            Oid = context.User.Oid(),
        });

        return next(context);
    }
}
