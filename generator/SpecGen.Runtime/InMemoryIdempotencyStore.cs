using System.Collections.Concurrent;

namespace SpecGen.Runtime;

/// <summary>
/// 프로세스 내 멱등 저장소. 운영에서는 DB/Redis 구현으로 교체하되 동일 계약을 유지한다.
/// InFlight 상태를 통해 동일 키의 동시 실행을 차단한다.
/// </summary>
public sealed class InMemoryIdempotencyStore<T> : IIdempotencyStore<T>
{
    private sealed class Entry(DateTimeOffset expiresAt)
    {
        public T Value { get; set; } = default!;
        public bool InFlight { get; set; } = true;
        public DateTimeOffset ExpiresAt { get; set; } = expiresAt;
    }

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly TimeSpan _retention;
    private readonly Func<DateTimeOffset> _now;
    private int _operations;

    public InMemoryIdempotencyStore(TimeSpan? retention = null, Func<DateTimeOffset>? now = null)
    {
        _retention = retention ?? TimeSpan.FromMinutes(10);
        if (_retention <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(retention), "보존 시간은 0보다 커야 합니다.");
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public IdempotencyBeginResult TryBegin(string key, out T value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        CleanupExpiredIfNeeded();

        while (true)
        {
            if (_entries.TryGetValue(key, out var existing))
            {
                lock (existing)
                {
                    if (existing.ExpiresAt <= _now())
                    {
                        _entries.TryRemove(key, out _);
                        continue;
                    }

                    if (existing.InFlight)
                    {
                        value = default!;
                        return IdempotencyBeginResult.InFlight;
                    }

                    value = existing.Value;
                    return IdempotencyBeginResult.Completed;
                }
            }

            var entry = new Entry(_now() + _retention);
            if (_entries.TryAdd(key, entry))
            {
                value = default!;
                return IdempotencyBeginResult.Started;
            }
        }
    }

    public void Complete(string key, T value)
    {
        if (!_entries.TryGetValue(key, out var entry)) return;

        lock (entry)
        {
            entry.Value = value;
            entry.InFlight = false;
            entry.ExpiresAt = _now() + _retention;
        }
    }

    public void Abandon(string key) => _entries.TryRemove(key, out _);

    private void CleanupExpiredIfNeeded()
    {
        // 256회마다 만료 항목을 회수 — 무기한 성장을 막는 저비용 정책.
        if ((Interlocked.Increment(ref _operations) & 0xFF) != 0) return;

        var now = _now();
        foreach (var pair in _entries)
        {
            if (pair.Value.ExpiresAt <= now) _entries.TryRemove(pair.Key, out _);
        }
    }
}
