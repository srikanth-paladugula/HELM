namespace DurableAgent.Worker.Copilot;

/// <summary>
/// Thrown when the model/Copilot session is rate-limited (<c>session.error errorType:"rate_limit"</c>)
/// or a GitHub secondary rate limit is hit (spec Appendix C / 13a). <c>RunAgentTurn</c> applies a
/// bounded exponential backoff and retries in-attempt; DTS remains the durable long-horizon retry.
/// </summary>
public sealed class RateLimitedException : Exception
{
    /// <summary>Initializes the exception.</summary>
    public RateLimitedException()
        : base("The Copilot session is rate-limited.")
    {
    }

    /// <summary>Initializes the exception with a message.</summary>
    /// <param name="message">The error message.</param>
    public RateLimitedException(string message)
        : base(message)
    {
    }

    /// <summary>Initializes the exception with a message and inner cause.</summary>
    /// <param name="message">The error message.</param>
    /// <param name="inner">The underlying cause.</param>
    public RateLimitedException(string message, Exception inner)
        : base(message, inner)
    {
    }
}
