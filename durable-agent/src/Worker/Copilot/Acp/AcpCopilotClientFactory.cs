using System.Diagnostics;
using DurableAgent.Worker.Activities;
using Microsoft.Extensions.Logging;

namespace DurableAgent.Worker.Copilot.Acp;

/// <summary>
/// An <see cref="ICopilotClientFactory"/> that lazily spawns one GitHub Copilot CLI ACP server
/// process per replica (<c>copilot --acp --stdio</c>) and shares it across conversations (spec §11.2:
/// one client per replica; per-conversation affinity is a warm-cache optimization only). The single
/// shared process uses the machine's ambient Copilot authentication.
/// </summary>
public sealed class AcpCopilotClientFactory : ICopilotClientFactory, IAsyncDisposable
{
    private readonly CopilotCliOptions _options;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<AcpCopilotClientFactory> _logger;
    private readonly IProgressPublisher _progress;
    private readonly Lock _gate = new();
    private AcpCopilotClient? _client;

    /// <summary>Initializes the factory.</summary>
    /// <param name="options">The CLI options.</param>
    /// <param name="loggerFactory">Logger factory for the connection/client.</param>
    /// <param name="progress">The intra-turn progress publisher (§13.2).</param>
    public AcpCopilotClientFactory(CopilotCliOptions options, ILoggerFactory loggerFactory, IProgressPublisher progress)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _loggerFactory = loggerFactory ?? throw new ArgumentNullException(nameof(loggerFactory));
        _logger = loggerFactory.CreateLogger<AcpCopilotClientFactory>();
        _progress = progress ?? throw new ArgumentNullException(nameof(progress));
    }

    /// <inheritdoc />
    public ICopilotClient GetClient(string conversationId)
    {
        if (_client is not null)
        {
            return _client;
        }

        lock (_gate)
        {
            _client ??= Spawn();
        }

        return _client;
    }

    private AcpCopilotClient Spawn()
    {
        var exe = string.IsNullOrWhiteSpace(_options.Path) ? "copilot" : _options.Path;

        var psi = new ProcessStartInfo
        {
            FileName = exe,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardInputEncoding = AcpConnection.StdioEncoding,
            StandardOutputEncoding = AcpConnection.StdioEncoding,
            WorkingDirectory = string.IsNullOrWhiteSpace(_options.WorkspaceRoot)
                ? Directory.GetCurrentDirectory()
                : _options.WorkspaceRoot,
        };

        psi.ArgumentList.Add("--acp");
        psi.ArgumentList.Add("--stdio");
        psi.ArgumentList.Add("--no-auto-update");
        psi.ArgumentList.Add("--log-level");
        psi.ArgumentList.Add("error");
        if (!string.IsNullOrWhiteSpace(_options.Model))
        {
            psi.ArgumentList.Add("--model");
            psi.ArgumentList.Add(_options.Model);
        }

        if (_options.AllowAllTools)
        {
            psi.ArgumentList.Add("--allow-all-tools");
        }

        _logger.LogInformation("Starting Copilot ACP server: {Exe} {Args}", exe, string.Join(' ', psi.ArgumentList));

        var process = Process.Start(psi)
            ?? throw new InvalidOperationException($"Failed to start Copilot CLI '{exe}'.");

        DrainStdErr(process);

        var connection = new AcpConnection(process, _loggerFactory.CreateLogger<AcpConnection>());
        connection.Start();
        return new AcpCopilotClient(connection, _options, _loggerFactory.CreateLogger<AcpCopilotClient>(), _progress);
    }

    private void DrainStdErr(Process process)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                string? line;
                while ((line = await process.StandardError.ReadLineAsync().ConfigureAwait(false)) is not null)
                {
                    if (!string.IsNullOrWhiteSpace(line))
                    {
                        _logger.LogDebug("copilot-acp stderr: {Line}", line);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Copilot ACP stderr drain ended.");
            }
        });
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        AcpCopilotClient? client;
        lock (_gate)
        {
            client = _client;
            _client = null;
        }

        if (client is not null)
        {
            await client.DisposeAsync().ConfigureAwait(false);
        }
    }
}
