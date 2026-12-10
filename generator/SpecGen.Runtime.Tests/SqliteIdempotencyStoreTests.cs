using Microsoft.Data.Sqlite;
using SpecGen.Runtime.Conformance;
using Xunit;

namespace SpecGen.Runtime.Tests;

public class SqliteIdempotencyStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        $"specgen-sqlite-{Guid.NewGuid():N}");

    private string DatabasePath => Path.Combine(_directory, "state.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void TryBegin_Complete_AndReopen_PersistsResponse()
    {
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        using (var store = NewStore(() => now))
        {
            Assert.Equal(IdempotencyBeginResult.Started, store.TryBegin("task-1", out _));
            Assert.Equal(IdempotencyBeginResult.InFlight, store.TryBegin("task-1", out _));

            store.Complete("task-1", RuntimeResponse.Ok(new { ok = true }));

            Assert.Equal(IdempotencyBeginResult.Completed, store.TryBegin("task-1", out var cached));
            Assert.NotNull(cached);
            Assert.Equal(200, cached.StatusCode);
        }

        using (var reopened = NewStore(() => now))
        {
            Assert.Equal(IdempotencyBeginResult.Completed, reopened.TryBegin("task-1", out var cached));
            Assert.NotNull(cached);
            Assert.Equal(200, cached.StatusCode);
        }
    }

    [Fact]
    public void Abandon_AllowsRetry()
    {
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        using var store = NewStore(() => now);

        Assert.Equal(IdempotencyBeginResult.Started, store.TryBegin("task-2", out _));
        store.Abandon("task-2");

        Assert.Equal(IdempotencyBeginResult.Started, store.TryBegin("task-2", out _));
    }

    [Fact]
    public void ExpiredLease_AllowsTakeover()
    {
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        using var store = NewStore(() => now, leaseTimeout: TimeSpan.FromMinutes(1));

        Assert.Equal(IdempotencyBeginResult.Started, store.TryBegin("task-3", out _));

        now = now.AddMinutes(2);
        Assert.Equal(IdempotencyBeginResult.Started, store.TryBegin("task-3", out _));
    }

    [Fact]
    public async Task Runtime_WithSqliteStore_SendsOnlyOnce_ForSameIdempotencyKey()
    {
        var spec = TestHarness.TutorialSpec();
        var transport = new InMemoryTransport();
        using var store = NewStore(() => DateTimeOffset.UtcNow);

        await using var runtime = new RuntimeBuilder(spec)
            .UseTransport(transport)
            .UseOptions(TestHarness.CreateOptions())
            .UseOutboundStore(store)
            .Build();

        await runtime.StartAsync();
        var options = new RuntimeCallOptions { IdempotencyKey = "task-T-1" };

        var first = await runtime.InvokeAsync("CreateTask", new { task_id = "T-1" }, options);
        var second = await runtime.InvokeAsync("CreateTask", new { task_id = "T-1" }, options);

        Assert.Equal(200, first.StatusCode);
        Assert.Equal(200, second.StatusCode);
        Assert.Single(transport.SentRequests);
    }

    private SqliteIdempotencyStore<RuntimeResponse> NewStore(
        Func<DateTimeOffset> now,
        TimeSpan? leaseTimeout = null) =>
        new(
            DatabasePath,
            retention: TimeSpan.FromDays(1),
            leaseTimeout: leaseTimeout ?? TimeSpan.FromMinutes(2),
            now: now);
}
