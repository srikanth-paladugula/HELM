using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace DurableAgent.Worker.Copilot.Acp;

/// <summary>An ACP JSON-RPC error returned by the agent (spec: ACP over NDJSON stdio).</summary>
public sealed class AcpRpcException : Exception
{
    /// <summary>The JSON-RPC error code.</summary>
    public int Code { get; }

    /// <summary>Initializes the exception.</summary>
    /// <param name="code">The JSON-RPC error code.</param>
    /// <param name="message">The error message.</param>
    public AcpRpcException(int code, string message)
        : base(message) => Code = code;
}

/// <summary>
/// A minimal Agent Client Protocol (ACP) peer over a child process's stdio, framed as
/// newline-delimited JSON (NDJSON). It correlates request/response pairs by <c>id</c>, routes
/// agent-&gt;client requests (e.g. <c>session/request_permission</c>) to <see cref="OnRequest"/>, and
/// fans out one-way notifications (e.g. <c>session/update</c>) to <see cref="OnNotification"/>. This
/// is the transport the Copilot CLI (<c>copilot --acp --stdio</c>) speaks.
/// </summary>
public sealed class AcpConnection : IAsyncDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly System.Diagnostics.Process _process;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonNode?>> _pending = new();
    private readonly CancellationTokenSource _cts = new();
    private long _nextId;
    private Task? _readLoop;

    /// <summary>Handles an agent-&gt;client request; returns the JSON result (or throws to error).</summary>
    public Func<string, JsonObject, CancellationToken, Task<JsonNode?>>? OnRequest { get; set; }

    /// <summary>Handles an agent-&gt;client notification (no response).</summary>
    public Action<string, JsonObject>? OnNotification { get; set; }

    /// <summary>Initializes the connection over an already-started process.</summary>
    /// <param name="process">The spawned ACP server process (stdin/stdout redirected).</param>
    /// <param name="logger">Logger for non-fatal transport diagnostics.</param>
    public AcpConnection(System.Diagnostics.Process process, ILogger logger)
    {
        _process = process ?? throw new ArgumentNullException(nameof(process));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Starts the background read loop.</summary>
    public void Start() => _readLoop ??= Task.Run(ReadLoopAsync);

    /// <summary>Sends a request and awaits its correlated response.</summary>
    /// <param name="method">The JSON-RPC method.</param>
    /// <param name="parameters">The params object.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The result node (may be null).</returns>
    public async Task<JsonNode?> RequestAsync(string method, JsonObject parameters, CancellationToken ct)
    {
        var id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;

        var envelope = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method,
            ["params"] = parameters,
        };

        await WriteAsync(envelope, ct).ConfigureAwait(false);

        using var reg = ct.Register(() => tcs.TrySetCanceled(ct));
        using var linked = _cts.Token.Register(() => tcs.TrySetException(new IOException("ACP connection closed.")));
        return await tcs.Task.ConfigureAwait(false);
    }

    /// <summary>Sends a one-way notification (no response expected).</summary>
    /// <param name="method">The JSON-RPC method.</param>
    /// <param name="parameters">The params object.</param>
    /// <param name="ct">Cancellation token.</param>
    public async Task NotifyAsync(string method, JsonObject parameters, CancellationToken ct)
    {
        var envelope = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["method"] = method,
            ["params"] = parameters,
        };
        await WriteAsync(envelope, ct).ConfigureAwait(false);
    }

    private async Task WriteAsync(JsonObject envelope, CancellationToken ct)
    {
        var line = envelope.ToJsonString(Json);
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _process.StandardInput.WriteAsync(line.AsMemory(), ct).ConfigureAwait(false);
            await _process.StandardInput.WriteAsync("\n".AsMemory(), ct).ConfigureAwait(false);
            await _process.StandardInput.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var line = await _process.StandardOutput.ReadLineAsync(_cts.Token).ConfigureAwait(false);
                if (line is null)
                {
                    break; // stdout closed — process exited.
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                DispatchLine(line);
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "ACP read loop terminated unexpectedly.");
        }
        finally
        {
            FaultAllPending(new IOException("ACP connection closed."));
        }
    }

    private void DispatchLine(string line)
    {
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(line);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Discarding malformed ACP line.");
            return;
        }

        if (node is not JsonObject obj)
        {
            return;
        }

        var hasId = obj.TryGetPropertyValue("id", out var idNode) && idNode is not null;
        var hasMethod = obj.TryGetPropertyValue("method", out var methodNode) && methodNode is not null;

        if (hasId && !hasMethod)
        {
            CompleteResponse(idNode!, obj);
            return;
        }

        if (hasMethod)
        {
            var method = methodNode!.GetValue<string>();
            var parameters = obj["params"] as JsonObject ?? new JsonObject();
            if (hasId)
            {
                _ = HandleRequestAsync(idNode!.GetValue<long>(), method, parameters);
            }
            else
            {
                try
                {
                    OnNotification?.Invoke(method, parameters);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "ACP notification handler for {Method} threw.", method);
                }
            }
        }
    }

    private void CompleteResponse(JsonNode idNode, JsonObject obj)
    {
        var id = idNode.GetValue<long>();
        if (!_pending.TryRemove(id, out var tcs))
        {
            return;
        }

        if (obj["error"] is JsonObject error)
        {
            var code = error["code"]?.GetValue<int>() ?? -32000;
            var message = error["message"]?.GetValue<string>() ?? "ACP error.";
            tcs.TrySetException(new AcpRpcException(code, message));
            return;
        }

        tcs.TrySetResult(obj["result"]?.DeepClone());
    }

    private async Task HandleRequestAsync(long id, string method, JsonObject parameters)
    {
        JsonObject response;
        try
        {
            var handler = OnRequest;
            var result = handler is null
                ? throw new AcpRpcException(-32601, $"No handler for {method}.")
                : await handler(method, parameters, _cts.Token).ConfigureAwait(false);
            response = new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["result"] = result ?? new JsonObject(),
            };
        }
        catch (Exception ex)
        {
            response = new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["error"] = new JsonObject
                {
                    ["code"] = ex is AcpRpcException rpc ? rpc.Code : -32000,
                    ["message"] = ex.Message,
                },
            };
        }

        try
        {
            await WriteAsync(response, _cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed writing ACP response for {Method}.", method);
        }
    }

    private void FaultAllPending(Exception ex)
    {
        foreach (var key in _pending.Keys)
        {
            if (_pending.TryRemove(key, out var tcs))
            {
                tcs.TrySetException(ex);
            }
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);
        FaultAllPending(new IOException("ACP connection disposed."));

        try
        {
            if (!_process.HasExited)
            {
                try { _process.StandardInput.Close(); } catch (IOException) { /* pipe already gone */ }
                if (!_process.WaitForExit(2000))
                {
                    _process.Kill(entireProcessTree: true);
                }
            }
        }
        catch (InvalidOperationException)
        {
            // Process already gone.
        }

        _writeLock.Dispose();
        _cts.Dispose();
        _process.Dispose();
    }

    // Kept to document the transport uses UTF-8 without BOM for stdio framing.
    internal static Encoding StdioEncoding { get; } = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
}
