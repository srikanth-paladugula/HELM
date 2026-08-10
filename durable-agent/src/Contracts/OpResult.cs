namespace DurableAgent.Contracts;

/// <summary>A generic success/error envelope for operations (spec §4.8).</summary>
/// <param name="Ok">Whether the operation succeeded.</param>
/// <param name="ErrorCode">A stable error code when <paramref name="Ok"/> is false.</param>
/// <param name="Detail">Optional human-readable detail.</param>
public record OpResult(bool Ok, string? ErrorCode, string? Detail);
