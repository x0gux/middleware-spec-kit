using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace SpecGen.Runtime;

/// <summary>
/// SQLite 기반 멱등 저장소. 완료 응답은 보존하고, in-flight 행은 lease 만료 후
/// 다른 프로세스가 인수할 수 있어 프로세스 비정상 종료에도 영구 교착되지 않는다.
/// </summary>
public sealed class SqliteIdempotencyStore<T> : IIdempotencyStore<T>, IDisposable
{
    private const string TableName = "specgen_idempotency";

    private readonly string _connectionString;
    private readonly TimeSpan _retention;
    private readonly TimeSpan _leaseTimeout;
    private readonly Func<DateTimeOffset> _now;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _initGate = new();

    private bool _initialized;
    private bool _disposed;

    public SqliteIdempotencyStore(
        string databasePath,
        TimeSpan? retention = null,
        TimeSpan? leaseTimeout = null,
        Func<DateTimeOffset>? now = null)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
            throw new ArgumentException("SQLite 데이터베이스 경로가 필요합니다.", nameof(databasePath));

        var fullPath = Path.GetFullPath(databasePath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
        }.ToString();

        _retention = retention ?? TimeSpan.FromDays(1);
        _leaseTimeout = leaseTimeout ?? TimeSpan.FromMinutes(2);

        if (_retention <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(retention), "보존 시간은 0보다 커야 합니다.");
        if (_leaseTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(leaseTimeout), "lease 시간은 0보다 커야 합니다.");

        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public IdempotencyBeginResult TryBegin(string key, out T value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ThrowIfDisposed();
        EnsureInitialized();

        value = default!;
        _gate.Wait();
        try
        {
            var now = NowMilliseconds();
            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();

            CleanupExpired(connection, transaction, now);
            DeleteStaleInflight(connection, transaction, key, now);
            var inserted = InsertInflight(connection, transaction, key, now);

            var (status, json) = ReadRow(connection, transaction, key);
            if (status == "completed")
            {
                if (json is null)
                    throw new InvalidOperationException($"완료된 멱등 키에 값이 없습니다: {key}");

                var completed = JsonSerializer.Deserialize<T>(json);
                if (completed is null)
                    throw new InvalidOperationException($"멱등 응답 역직렬화에 실패했습니다: {key}");

                value = completed;
                transaction.Commit();
                return IdempotencyBeginResult.Completed;
            }

            transaction.Commit();
            return inserted > 0
                ? IdempotencyBeginResult.Started
                : IdempotencyBeginResult.InFlight;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Complete(string key, T value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ThrowIfDisposed();
        EnsureInitialized();

        _gate.Wait();
        try
        {
            var now = NowMilliseconds();
            var json = JsonSerializer.Serialize(value);

            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                UPDATE {TableName}
                SET status = 'completed', value = $value, updated_at = $now, lease_until = NULL
                WHERE key = $key
                """;
            command.Parameters.AddWithValue("$key", key);
            command.Parameters.AddWithValue("$value", json);
            command.Parameters.AddWithValue("$now", now);

            if (command.ExecuteNonQuery() == 0)
            {
                using var insert = connection.CreateCommand();
                insert.CommandText = $"""
                    INSERT INTO {TableName} (key, status, value, updated_at, lease_until)
                    VALUES ($key, 'completed', $value, $now, NULL)
                    """;
                insert.Parameters.AddWithValue("$key", key);
                insert.Parameters.AddWithValue("$value", json);
                insert.Parameters.AddWithValue("$now", now);
                insert.ExecuteNonQuery();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Abandon(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ThrowIfDisposed();
        EnsureInitialized();

        _gate.Wait();
        try
        {
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = $"DELETE FROM {TableName} WHERE key = $key AND status = 'inflight'";
            command.Parameters.AddWithValue("$key", key);
            command.ExecuteNonQuery();
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _gate.Dispose();
    }

    private void EnsureInitialized()
    {
        if (_initialized) return;

        lock (_initGate)
        {
            if (_initialized) return;

            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                CREATE TABLE IF NOT EXISTS {TableName} (
                    key TEXT PRIMARY KEY,
                    status TEXT NOT NULL,
                    value TEXT NULL,
                    updated_at INTEGER NOT NULL,
                    lease_until INTEGER NULL
                );
                CREATE INDEX IF NOT EXISTS ix_{TableName}_updated_at
                    ON {TableName} (updated_at);
                """;
            command.ExecuteNonQuery();
            _initialized = true;
        }
    }

    private SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();

        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA busy_timeout = 5000; PRAGMA journal_mode = WAL;";
        command.ExecuteNonQuery();
        return connection;
    }

    private void CleanupExpired(
        SqliteConnection connection,
        SqliteTransaction transaction,
        long now)
    {
        var cutoff = now - (long)_retention.TotalMilliseconds;

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            DELETE FROM {TableName}
            WHERE (status = 'completed' AND updated_at < $cutoff)
               OR (status = 'inflight' AND lease_until IS NOT NULL AND lease_until < $now)
            """;
        command.Parameters.AddWithValue("$cutoff", cutoff);
        command.Parameters.AddWithValue("$now", now);
        command.ExecuteNonQuery();
    }

    private void DeleteStaleInflight(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string key,
        long now)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            DELETE FROM {TableName}
            WHERE key = $key
              AND status = 'inflight'
              AND lease_until IS NOT NULL
              AND lease_until < $now
            """;
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$now", now);
        command.ExecuteNonQuery();
    }

    private int InsertInflight(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string key,
        long now)
    {
        var leaseUntil = now + (long)_leaseTimeout.TotalMilliseconds;

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            INSERT INTO {TableName} (key, status, value, updated_at, lease_until)
            VALUES ($key, 'inflight', NULL, $now, $leaseUntil)
            ON CONFLICT(key) DO NOTHING
            """;
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$now", now);
        command.Parameters.AddWithValue("$leaseUntil", leaseUntil);
        return command.ExecuteNonQuery();
    }

    private static (string Status, string? Value) ReadRow(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string key)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT status, value FROM {TableName} WHERE key = $key";
        command.Parameters.AddWithValue("$key", key);

        using var reader = command.ExecuteReader();
        if (!reader.Read())
            throw new InvalidOperationException($"멱등 키 행을 찾을 수 없습니다: {key}");

        return (reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1));
    }

    private long NowMilliseconds() => _now().ToUnixTimeMilliseconds();

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(SqliteIdempotencyStore<T>));
    }
}
