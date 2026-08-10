namespace DurableAgent.Shared.Tokens;

/// <summary>
/// Thrown when a per-user GitHub token cannot be refreshed and the user must re-link (spec §7.3).
/// Surfaces as a terminal "re-link required" turn.
/// </summary>
public sealed class ReLinkRequiredException : Exception
{
    /// <summary>Initializes the exception for a user.</summary>
    /// <param name="oid">Entra object id of the user who must re-link.</param>
    public ReLinkRequiredException(string oid)
        : base("GitHub re-link required.") => Oid = oid;

    /// <summary>Initializes the exception with a message and inner cause.</summary>
    /// <param name="oid">Entra object id of the user who must re-link.</param>
    /// <param name="message">The error message.</param>
    /// <param name="inner">The underlying cause.</param>
    public ReLinkRequiredException(string oid, string message, Exception? inner)
        : base(message, inner) => Oid = oid;

    /// <summary>Entra object id of the user who must re-link.</summary>
    public string Oid { get; }
}
