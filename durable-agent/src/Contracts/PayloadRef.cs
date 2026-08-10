namespace DurableAgent.Contracts;

/// <summary>Whether a <see cref="PayloadRef"/> carries its content inline or as a blob pointer.</summary>
public enum PayloadKind
{
    /// <summary>Content is embedded in <see cref="PayloadRef.Inline"/> (UTF-8, ≤ inline max bytes).</summary>
    Inline,

    /// <summary>Content lives in a private, MI-readable blob referenced by <see cref="PayloadRef.BlobUri"/>.</summary>
    Blob,
}

/// <summary>
/// Carries data across a Durable Task boundary either inline or as a blob pointer (spec §4.1, D4).
/// Producers call <c>IPayloadStore.PackAsync</c>; consumers call <c>IPayloadStore.UnpackAsync</c>.
/// This is the uniform envelope that neutralizes the DTS ~1 MB payload ceiling (C4).
/// </summary>
public record PayloadRef
{
    /// <summary>Inline vs. blob-backed.</summary>
    public PayloadKind Kind { get; init; }

    /// <summary>The inline content when <see cref="Kind"/> is <see cref="PayloadKind.Inline"/> (≤ 200 KB UTF-8).</summary>
    public string? Inline { get; init; }

    /// <summary>The private, MI-readable blob URI when <see cref="Kind"/> is <see cref="PayloadKind.Blob"/>.</summary>
    public string? BlobUri { get; init; }

    /// <summary>MIME content type, e.g. <c>application/json</c> or <c>text/markdown</c>.</summary>
    public string? ContentType { get; init; }

    /// <summary>Uncompressed size of the content in bytes.</summary>
    public long SizeBytes { get; init; }

    /// <summary>SHA-256 of the content (hex) for integrity and blob dedupe.</summary>
    public string Sha256 { get; init; } = "";
}
