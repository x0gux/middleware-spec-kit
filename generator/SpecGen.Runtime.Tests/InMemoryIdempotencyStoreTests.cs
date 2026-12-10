using Xunit;

namespace SpecGen.Runtime.Tests;

public class InMemoryIdempotencyStoreTests
{
    [Fact]
    public void Complete_ThenTryBegin_ReturnsCompletedValue()
    {
        var store = new InMemoryIdempotencyStore<string>();

        Assert.Equal(IdempotencyBeginResult.Started, store.TryBegin("key", out _));
        store.Complete("key", "value");

        Assert.Equal(IdempotencyBeginResult.Completed, store.TryBegin("key", out var value));
        Assert.Equal("value", value);
    }

    [Fact]
    public void TryBegin_WhileInFlight_ReturnsInFlight()
    {
        var store = new InMemoryIdempotencyStore<string>();

        Assert.Equal(IdempotencyBeginResult.Started, store.TryBegin("key", out _));
        Assert.Equal(IdempotencyBeginResult.InFlight, store.TryBegin("key", out _));
    }

    [Fact]
    public void Abandon_AllowsSameKeyToStartAgain()
    {
        var store = new InMemoryIdempotencyStore<string>();

        Assert.Equal(IdempotencyBeginResult.Started, store.TryBegin("key", out _));
        store.Abandon("key");
        Assert.Equal(IdempotencyBeginResult.Started, store.TryBegin("key", out _));
    }

    [Fact]
    public void ExpiredEntry_CanStartAgain()
    {
        var now = DateTimeOffset.UtcNow;
        var store = new InMemoryIdempotencyStore<string>(
            retention: TimeSpan.FromMilliseconds(10),
            now: () => now);

        Assert.Equal(IdempotencyBeginResult.Started, store.TryBegin("key", out _));
        store.Complete("key", "value");

        now = now.AddSeconds(1);
        Assert.Equal(IdempotencyBeginResult.Started, store.TryBegin("key", out _));
    }

    [Fact]
    public void EmptyKey_IsRejected()
    {
        var store = new InMemoryIdempotencyStore<string>();
        Assert.Throws<ArgumentException>(() => store.TryBegin(" ", out _));
    }
}
