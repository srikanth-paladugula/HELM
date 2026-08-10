using System.Diagnostics.Metrics;
using DurableAgent.Contracts;
using DurableAgent.Shared.Telemetry;

namespace DurableAgent.Worker.Tests.Telemetry;

/// <summary>Tests for the agent metrics instruments (spec §15.3 — Phase 10 verify).</summary>
public sealed class AgentMetricsTests
{
    [Fact]
    public void RecordTurn_EmitsTokenCounters()
    {
        var measurements = new List<(string Name, long Value)>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == AgentTelemetry.AgentSourceName)
                {
                    l.EnableMeasurementEvents(instrument);
                }
            },
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) =>
            measurements.Add((instrument.Name, value)));
        listener.Start();

        using var metrics = new AgentMetrics();
        metrics.RecordTurn(new TurnTelemetry("conv-1", "conv-1", "turn-1", "sess-1", "oid-1", 100, 50, "api", null, []));

        Assert.Contains(measurements, m => m is { Name: "copilot.prompt_tokens", Value: 100 });
        Assert.Contains(measurements, m => m is { Name: "copilot.completion_tokens", Value: 50 });
    }

    [Fact]
    public void RecordTurn_EmitsCompactionEventWhenCompacted()
    {
        var compactionCount = 0;
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Name == "agent_compaction_events")
                {
                    l.EnableMeasurementEvents(instrument);
                }
            },
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) => compactionCount += (int)value);
        listener.Start();

        using var metrics = new AgentMetrics();
        var compaction = new CompactionEvent("ckpt-1", "T", 1000, 400, DateTimeOffset.UnixEpoch);
        metrics.RecordTurn(new TurnTelemetry("conv-1", "conv-1", "turn-1", "sess-1", "oid-1", 10, 5, "api", compaction, []));

        Assert.Equal(1, compactionCount);
    }
}
