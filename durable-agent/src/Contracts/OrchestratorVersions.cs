namespace DurableAgent.Contracts;

/// <summary>
/// Orchestrator version identifiers (spec §3.2). Orchestrator types are version-suffixed
/// (e.g. <c>AgentOrchestrator_v1</c>); a conversation pins its version at start and never changes it.
/// </summary>
public static class OrchestratorVersions
{
    /// <summary>The version new conversations pin to.</summary>
    public const string Current = "v1";
}
