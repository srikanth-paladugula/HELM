using System.Text.RegularExpressions;

namespace DurableAgent.Worker.Copilot;

/// <summary>
/// The <c>onPostToolUse</c> redaction core (spec §11.11, §15.4): strips common secret patterns from
/// tool results before they reach context or the audit Blob. Never logs the original value.
/// </summary>
public static partial class SecretRedactor
{
    private const string Mask = "***REDACTED***";

    /// <summary>Redacts secrets from the given text.</summary>
    /// <param name="input">The text to redact.</param>
    /// <returns>The redacted text.</returns>
    public static string Redact(string input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return input;
        }

        var result = GitHubTokenPattern().Replace(input, Mask);
        result = BearerPattern().Replace(result, $"Bearer {Mask}");
        result = KeyValuePattern().Replace(result, $"$1={Mask}");
        return result;
    }

    [GeneratedRegex(@"gh[posru]_[A-Za-z0-9]{20,}")]
    private static partial Regex GitHubTokenPattern();

    [GeneratedRegex(@"(?i)bearer\s+[A-Za-z0-9\-._~+/]+=*")]
    private static partial Regex BearerPattern();

    [GeneratedRegex(@"(?i)(api[_-]?key|secret|password|token)\s*[:=]\s*\S+")]
    private static partial Regex KeyValuePattern();
}
