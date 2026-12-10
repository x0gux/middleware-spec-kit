using Xunit;

namespace SpecGen.Runtime.Tests;

public class RetryPolicyTests
{
    [Fact]
    public void DelayFor_UsesExponentialBackoff_AndCapsAtMaxDelay()
    {
        var policy = new RetryPolicy
        {
            MaxAttempts = 5,
            BaseDelay = TimeSpan.FromMilliseconds(10),
            MaxDelay = TimeSpan.FromMilliseconds(25),
        };

        Assert.Equal(TimeSpan.FromMilliseconds(10), policy.DelayFor(1));
        Assert.Equal(TimeSpan.FromMilliseconds(20), policy.DelayFor(2));
        Assert.Equal(TimeSpan.FromMilliseconds(25), policy.DelayFor(3));
        Assert.Equal(TimeSpan.FromMilliseconds(25), policy.DelayFor(4));
    }

    [Fact]
    public void CanRetry_RespectsMaxAttempts_FailureKind_AndTimeoutPolicy()
    {
        var policy = new RetryPolicy { MaxAttempts = 3, RetryOnTimeout = true };

        Assert.True(policy.CanRetry(1, RuntimeFailureKind.Transient));
        Assert.True(policy.CanRetry(2, RuntimeFailureKind.Timeout));
        Assert.False(policy.CanRetry(3, RuntimeFailureKind.Transient));
        Assert.False(policy.CanRetry(1, RuntimeFailureKind.Permanent));

        var noTimeoutRetry = new RetryPolicy { MaxAttempts = 3, RetryOnTimeout = false };
        Assert.False(noTimeoutRetry.CanRetry(1, RuntimeFailureKind.Timeout));
    }

    [Fact]
    public void DelayFor_RejectsInvalidAttemptNumber()
    {
        var policy = new RetryPolicy();
        Assert.Throws<ArgumentOutOfRangeException>(() => policy.DelayFor(0));
    }

    [Fact]
    public void Validate_RejectsInvalidPolicy()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new RetryPolicy { MaxAttempts = 0 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new RetryPolicy { BaseDelay = TimeSpan.FromMilliseconds(-1) }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new RetryPolicy { MaxDelay = TimeSpan.FromMilliseconds(-1) }.Validate());
    }
}
