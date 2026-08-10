using System.Diagnostics;
using OpenTelemetry;

namespace DurableAgent.Shared.Correlation;

/// <summary>
/// An OpenTelemetry span processor that stamps the mandatory correlation dimensions
/// (spec §3.4, §15.1) onto every activity from the ambient <see cref="CorrelationContext"/>. This is
/// the host-neutral replacement for the classic <c>ITelemetryInitializer</c> and works in both the
/// API and worker hosts.
/// </summary>
public sealed class CorrelationEnrichmentProcessor : BaseProcessor<Activity>
{
    /// <summary>Stamps correlation tags as each activity starts.</summary>
    /// <param name="data">The activity being started.</param>
    public override void OnStart(Activity data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var c = CorrelationContext.Current;
        AddIfPresent(data, CorrelationContext.Tags.ConversationId, c.ConversationId);
        AddIfPresent(data, CorrelationContext.Tags.InstanceId, c.InstanceId);
        AddIfPresent(data, CorrelationContext.Tags.Oid, c.Oid);
        AddIfPresent(data, CorrelationContext.Tags.TurnId, c.TurnId);
        AddIfPresent(data, CorrelationContext.Tags.SessionId, c.SessionId);
    }

    private static void AddIfPresent(Activity activity, string name, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            activity.SetTag(name, value);
        }
    }
}
