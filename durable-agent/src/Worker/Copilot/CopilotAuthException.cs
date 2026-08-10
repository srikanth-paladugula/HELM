namespace DurableAgent.Worker.Copilot;

/// <summary>
/// Thrown by the Copilot session when the per-user GitHub token is rejected (HTTP 401) during a turn
/// (spec §10.1). <c>RunAgentTurn</c> refreshes the token once and retries; a second 401 surfaces as a
/// terminal re-link turn.
/// </summary>
public sealed class CopilotAuthException : Exception
{
    /// <summary>Initializes the exception.</summary>
    public CopilotAuthException()
        : base("The Copilot session rejected the GitHub token (401).")
    {
    }

    /// <summary>Initializes the exception with a message.</summary>
    /// <param name="message">The error message.</param>
    public CopilotAuthException(string message)
        : base(message)
    {
    }

    /// <summary>Initializes the exception with a message and inner cause.</summary>
    /// <param name="message">The error message.</param>
    /// <param name="inner">The underlying cause.</param>
    public CopilotAuthException(string message, Exception inner)
        : base(message, inner)
    {
    }
}
