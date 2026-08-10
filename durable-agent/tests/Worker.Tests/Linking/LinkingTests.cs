using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using DurableAgent.Contracts;
using DurableAgent.Linking;
using DurableAgent.Shared.Approvals;
using DurableAgent.Shared.Secrets;
using DurableAgent.Shared.Security;
using DurableAgent.Shared.Tokens;

namespace DurableAgent.Worker.Tests.Linking;

/// <summary>Tests for the linking crypto/token logic (spec §7 — Phase 7 verify).</summary>
public sealed class LinkingTests
{
    private static readonly byte[] Key = Encoding.UTF8.GetBytes("a-test-hmac-key-value");

    [Fact]
    public void HmacToken_RoundTripsAndRejectsTampering()
    {
        var token = HmacToken.Encode("""{"a":1}""", Key);

        Assert.True(HmacToken.TryDecode(token, Key, out var json));
        Assert.Equal("""{"a":1}""", json);

        var tampered = token[..^2] + (token[^1] == 'A' ? "BB" : "AA");
        Assert.False(HmacToken.TryDecode(tampered, Key, out _));
    }

    [Fact]
    public async Task StateSigner_RoundTripsAndRejectsTampering()
    {
        var secrets = new FakeSecretProvider();
        secrets.Set(SecretNames.HmacSigningKey, "state-key");
        var signer = new StateSigner(secrets, TimeProvider.System);

        var state = await signer.SignAsync("oid-123", CancellationToken.None);
        var payload = await signer.VerifyAsync(state, CancellationToken.None);

        Assert.NotNull(payload);
        Assert.Equal("oid-123", payload!.Oid);

        var tampered = "x" + state[1..];
        Assert.Null(await signer.VerifyAsync(tampered, CancellationToken.None));
    }

    [Fact]
    public async Task StateSigner_RejectsExpiredState()
    {
        var secrets = new FakeSecretProvider();
        secrets.Set(SecretNames.HmacSigningKey, "state-key");
        var time = new FixedTimeProvider(DateTimeOffset.UnixEpoch);
        var signer = new StateSigner(secrets, time);

        var state = await signer.SignAsync("oid-123", CancellationToken.None);
        time.Now = DateTimeOffset.UnixEpoch.AddMinutes(11);

        Assert.Null(await signer.VerifyAsync(state, CancellationToken.None));
    }

    [Fact]
    public async Task ApprovalTokenService_IssuesAndVerifies()
    {
        var secrets = new FakeSecretProvider();
        secrets.Set(SecretNames.HmacSigningKey, "appr-key");
        var time = new FixedTimeProvider(DateTimeOffset.UnixEpoch);
        var svc = new ApprovalTokenService(secrets, time);
        var request = new ApprovalRequest("appr-9", "graph.sendMail", new { }, "Send", "oid-approver", time.GetUtcNow(), TimeSpan.FromHours(1));

        var token = await svc.IssueAsync("conv-1", request, CancellationToken.None);
        var claims = await svc.VerifyAsync(token, CancellationToken.None);

        Assert.NotNull(claims);
        Assert.Equal("conv-1", claims!.ConversationId);
        Assert.Equal("appr-9", claims.ApprovalId);
        Assert.Equal("oid-approver", claims.ApproverOid);
    }

    [Fact]
    public async Task ApprovalTokenService_RejectsExpiredToken()
    {
        var secrets = new FakeSecretProvider();
        secrets.Set(SecretNames.HmacSigningKey, "appr-key");
        var time = new FixedTimeProvider(DateTimeOffset.UnixEpoch);
        var svc = new ApprovalTokenService(secrets, time);
        var request = new ApprovalRequest("appr-9", "t", new { }, "s", "oid-a", time.GetUtcNow(), TimeSpan.FromHours(1));

        var token = await svc.IssueAsync("conv-1", request, CancellationToken.None);
        time.Now = DateTimeOffset.UnixEpoch.AddHours(2);

        Assert.Null(await svc.VerifyAsync(token, CancellationToken.None));
    }

    [Fact]
    public void PkceGenerator_ChallengeIsS256OfVerifier()
    {
        var pair = PkceGenerator.Create();

        var expected = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(pair.Verifier)));
        Assert.Equal(expected, pair.Challenge);
        Assert.False(string.IsNullOrEmpty(pair.Verifier));
    }

    [Fact]
    public async Task TokenBroker_ReturnsCachedTokenWhenNotNearExpiry()
    {
        var secrets = new FakeSecretProvider();
        var time = new FixedTimeProvider(DateTimeOffset.UnixEpoch);
        secrets.Set(SecretNames.GhToken("oid-1"), "cached-token");
        secrets.Set(SecretNames.GhExp("oid-1"), time.GetUtcNow().AddHours(1).ToString("O"));
        var refresher = new CountingRefresher();
        var broker = new TokenBroker(secrets, new AlwaysAcquireGate(), refresher, time);

        var token = await broker.GetUsableTokenAsync("oid-1", CancellationToken.None);

        Assert.Equal("cached-token", token);
        Assert.Equal(0, refresher.Calls);
    }

    [Fact]
    public async Task TokenBroker_RefreshesWhenNearExpiry()
    {
        var secrets = new FakeSecretProvider();
        var time = new FixedTimeProvider(DateTimeOffset.UnixEpoch);
        secrets.Set(SecretNames.GhToken("oid-1"), "stale-token");
        secrets.Set(SecretNames.GhExp("oid-1"), time.GetUtcNow().AddSeconds(30).ToString("O"));
        var refresher = new CountingRefresher();
        var broker = new TokenBroker(secrets, new AlwaysAcquireGate(), refresher, time);

        var token = await broker.GetUsableTokenAsync("oid-1", CancellationToken.None);

        Assert.Equal("refreshed-token", token);
        Assert.Equal(1, refresher.Calls);
    }

    private sealed class FakeSecretProvider : ISecretProvider
    {
        private readonly Dictionary<string, string> _secrets = new(StringComparer.Ordinal);

        public void Set(string name, string value) => _secrets[name] = value;

        public Task<string?> GetAsync(string name, CancellationToken ct) =>
            Task.FromResult(_secrets.TryGetValue(name, out var v) ? v : null);

        public Task<string> GetRequiredAsync(string name, CancellationToken ct) => Task.FromResult(_secrets[name]);

        public void Invalidate(string name) => _secrets.Remove(name);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class CountingRefresher : IGitHubTokenRefresher
    {
        public int Calls { get; private set; }

        public Task<string> RefreshAsync(string oid, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult("refreshed-token");
        }
    }

    private sealed class AlwaysAcquireGate : ITokenLeaseGate
    {
        public Task<bool> TryAcquireAsync(string oid, CancellationToken ct) => Task.FromResult(true);

        public Task ReleaseAsync(string oid, CancellationToken ct) => Task.CompletedTask;
    }
}
