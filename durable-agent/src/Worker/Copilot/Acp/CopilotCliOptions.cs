using Microsoft.Extensions.Configuration;

namespace DurableAgent.Worker.Copilot.Acp;

/// <summary>
/// Local/dev options for driving the GitHub Copilot CLI as an ACP server over stdio
/// (<c>copilot --acp --stdio</c>). Bound from the <c>Cli</c> configuration section. In production the
/// design targets a CLI fleet via <c>RuntimeConnection.ForUri</c> (spec §11.2); this adapter is the
/// self-hosted, single-node path used when <see cref="Enabled"/> is set.
/// </summary>
public sealed class CopilotCliOptions
{
    /// <summary>Configuration section name.</summary>
    public const string Section = "Cli";

    /// <summary>Whether the real ACP CLI adapter is active (vs. the throwing deployment seam).</summary>
    public bool UseAcp { get; set; }

    /// <summary>Path to the <c>copilot</c> executable. Empty resolves <c>copilot</c> from PATH.</summary>
    public string Path { get; set; } = "";

    /// <summary>Model passed via <c>--model</c> (e.g. <c>gpt-4.1</c>, or <c>auto</c>).</summary>
    public string Model { get; set; } = "auto";

    /// <summary>
    /// Auto-approve all tools (<c>--allow-all-tools</c>). Required for non-interactive turns; the
    /// durable high-impact approval path is enforced separately (spec §8.4) and is out of scope for
    /// the local adapter.
    /// </summary>
    public bool AllowAllTools { get; set; } = true;

    /// <summary>Working directory the CLI is launched in (trusted dir). Empty uses the process cwd.</summary>
    public string WorkspaceRoot { get; set; } = "";

    /// <summary>Whether the adapter is enabled (alias for <see cref="UseAcp"/>).</summary>
    public bool Enabled => UseAcp;

    /// <summary>Binds options from the <c>Cli</c> section.</summary>
    /// <param name="config">The application configuration.</param>
    /// <returns>The bound options.</returns>
    public static CopilotCliOptions FromConfiguration(IConfiguration config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var options = new CopilotCliOptions();
        config.GetSection(Section).Bind(options);
        return options;
    }
}
