using DurableAgent.Shared.Concurrency;
using DurableAgent.Shared.Options;
using DurableAgent.Worker.Guards;
using Microsoft.Extensions.Options;

namespace DurableAgent.Worker.Tests.Limits;

/// <summary>Tests for the 13b runaway guards and the 13a per-user concurrency cap (spec Appendix C).</summary>
public sealed class LimitsTests
{
    [Fact]
    public void RunawayGuard_ToolBudget_ExceededPastCap()
    {
        Assert.False(RunawayGuard.IsToolBudgetExceeded(25, 25));
        Assert.True(RunawayGuard.IsToolBudgetExceeded(26, 25));
    }

    [Fact]
    public void RunawayGuard_ConversationExhausted_PastCap()
    {
        Assert.False(RunawayGuard.IsConversationExhausted(200, 200));
        Assert.True(RunawayGuard.IsConversationExhausted(201, 200));
    }

    [Fact]
    public void RunawayGuard_CostBudget_ExceededPastCap()
    {
        Assert.False(RunawayGuard.IsCostBudgetExceeded(100, 100));
        Assert.True(RunawayGuard.IsCostBudgetExceeded(101, 100));
    }

    [Fact]
    public void PerUserConcurrencyLimiter_CapsInFlightPerOid()
    {
        var limiter = new PerUserConcurrencyLimiter(
            Options.Create(new LimitsOptions { MaxConcurrentTurnsPerOid = 2 }));

        Assert.True(limiter.TryAcquire("oid-1"));
        Assert.True(limiter.TryAcquire("oid-1"));
        Assert.False(limiter.TryAcquire("oid-1")); // at capacity

        limiter.Release("oid-1");
        Assert.True(limiter.TryAcquire("oid-1")); // slot freed
    }

    [Fact]
    public void PerUserConcurrencyLimiter_IsolatesUsers()
    {
        var limiter = new PerUserConcurrencyLimiter(
            Options.Create(new LimitsOptions { MaxConcurrentTurnsPerOid = 1 }));

        Assert.True(limiter.TryAcquire("oid-a"));
        Assert.False(limiter.TryAcquire("oid-a"));
        Assert.True(limiter.TryAcquire("oid-b")); // different user, own budget
    }
}
