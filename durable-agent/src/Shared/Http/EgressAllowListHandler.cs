using DurableAgent.Shared.Options;
using Microsoft.Extensions.Options;

namespace DurableAgent.Shared.Http;

/// <summary>
/// A <see cref="DelegatingHandler"/> that fails fast when an outbound request targets a host outside
/// the configured egress allow-list (spec §14.4, §16). An empty allow-list permits all hosts.
/// </summary>
public sealed class EgressAllowListHandler : DelegatingHandler
{
    private readonly HashSet<string> _allowed;

    /// <summary>Initializes the handler from HTTP options.</summary>
    /// <param name="options">HTTP options carrying the comma-separated allow-list.</param>
    public EgressAllowListHandler(IOptions<HttpOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _allowed = new HashSet<string>(
            (options.Value.EgressAllowList ?? "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            StringComparer.OrdinalIgnoreCase);
    }

    /// <inheritdoc />
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var host = request.RequestUri?.Host;
        if (_allowed.Count > 0 && host is not null && !_allowed.Contains(host))
        {
            throw new HttpRequestException($"Egress to host '{host}' is not allow-listed.");
        }

        return base.SendAsync(request, cancellationToken);
    }
}
