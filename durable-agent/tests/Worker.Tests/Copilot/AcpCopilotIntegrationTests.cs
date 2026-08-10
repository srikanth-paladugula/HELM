using DurableAgent.Contracts;
using DurableAgent.Worker.Activities;
using DurableAgent.Worker.Copilot;
using DurableAgent.Worker.Copilot.Acp;
using DurableAgent.Worker.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace DurableAgent.Worker.Tests.Copilot;

/// <summary>
/// Integration tests for the real GitHub Copilot CLI ACP adapter (spec §11.2). These spawn
/// <c>copilot --acp --stdio</c> and exercise a full <c>initialize</c> → <c>session/new</c> →
/// <c>session/prompt</c> round-trip, proving the inner loop connects to the live CLI. They are
/// skipped automatically when the CLI is not installed, and use the machine's ambient Copilot auth.
/// </summary>
public sealed class AcpCopilotIntegrationTests
{
    private static readonly string? CopilotExe = ResolveCopilotExe();

    private const string SkipReason =
        "GitHub Copilot CLI not found. Install with `npm install -g @github/copilot` (or WinGet) and authenticate.";

    [SkippableFact]
    public async Task Create_and_prompt_returns_assistant_text()
    {
        Skip.If(CopilotExe is null, SkipReason);

        var options = new CopilotCliOptions
        {
            UseAcp = true,
            Path = CopilotExe!,
            Model = "auto",
            AllowAllTools = true,
            WorkspaceRoot = Path.GetTempPath(),
        };

        await using var factory = new AcpCopilotClientFactory(options, NullLoggerFactory.Instance, new NoOpProgressPublisher());
        var client = factory.GetClient("conv-acp-int");

        var config = new SessionConfig
        {
            SessionId = "agent-conv-acp-int",
            Model = "auto",
            GitHubToken = "ambient",
            SystemPrompt = "You are a terse assistant.",
        };

        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var session = await client.CreateSessionAsync(config, cts.Token);
        Assert.False(string.IsNullOrWhiteSpace(session.SessionId));

        var response = await session.SendAndWaitAsync(
            "Reply with exactly one word: pong", cts.Token);

        Assert.False(string.IsNullOrWhiteSpace(response));
        await session.DisposeAsync();
    }

    private static string? ResolveCopilotExe()
    {
        // Prefer the highest installed SDK CLI version, else fall back to PATH resolution.
        var sdkRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "github-copilot-sdk", "cli");

        if (Directory.Exists(sdkRoot))
        {
            var exe = Directory.EnumerateDirectories(sdkRoot)
                .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase)
                .Select(d => Path.Combine(d, OperatingSystem.IsWindows() ? "copilot.exe" : "copilot"))
                .FirstOrDefault(File.Exists);
            if (exe is not null)
            {
                return exe;
            }
        }

        return ResolveFromPath();
    }

    private static string? ResolveFromPath()
    {
        var pathVar = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(pathVar))
        {
            return null;
        }

        var names = OperatingSystem.IsWindows() ? new[] { "copilot.exe", "copilot.cmd" } : ["copilot"];
        foreach (var dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var name in names)
            {
                var candidate = Path.Combine(dir.Trim(), name);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }
}
