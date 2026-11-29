using System.Globalization;
using Batterio.Core.Abstractions;
using Microsoft.Data.Sqlite;

namespace Batterio.Core.Analytics;

/// <summary>
/// Stores battery samples in a local SQLite file.
/// </summary>
/// <remarks>
/// <para>
/// The schema version is tracked with <c>PRAGMA user_version</c>. Migrations are <b>additive only</b> (new tables, or new
/// columns with defaults), so an older build that meets a newer database keeps working: a database with a higher version
/// than this build knows is used as it is.
/// </para>
/// <para>
/// The file is created on the first write, never by a read. One long-lived connection is guarded by a gate; pooling is off so
/// that disposing the connection really releases the file and <see cref="DeleteAllAsync"/> can remove it. Each append is one
/// autocommitted insert in WAL mode, so a sample is durable even when Windows ends the process without running cleanup.
/// </para>
/// <para>
/// A corrupt file (SQLite result code 11 or 26) is deleted and recreated once. Any other failure to open or migrate is logged
/// and makes the store unavailable for the rest of the run: writes do nothing and reads return nothing. A statement that fails
/// on an open connection (for example a full disk) drops the connection and is rethrown, so the caller can log it and the next
/// call starts from a fresh connection.
/// </para>
/// </remarks>
public sealed class SqliteBatteryHistoryStore : IBatteryHistoryStore
{
    public const int CurrentSchemaVersion = 1;

    private const int SqliteCorrupt = 11;
    private const int SqliteNotADatabase = 26;

    private readonly string _path;
    private readonly IBatterioLog _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private SqliteConnection? _connection;
    private bool _unavailable;
    private bool _disposed;

    public SqliteBatteryHistoryStore(string databasePath, IBatterioLog? log = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        _path = Path.GetFullPath(databasePath);
        _log = log ?? new NullBatterioLog();
    }

    public string DatabasePath => _path;

    public bool HasStoredData => DatabaseFiles().Any(File.Exists);

    public async Task AppendAsync(BatterySample sample, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sample);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            var connection = OpenConnection(createIfMissing: true);
            if (connection is null)
            {
                return;
            }

            Execute<object?>(connection, command =>
            {
                command.CommandText =
                    "INSERT INTO battery_samples (device_id, recorded_at, percentage, is_charging) VALUES ($id, $at, $pct, $charging)";
                command.Parameters.AddWithValue("$id", sample.DeviceId);
                command.Parameters.AddWithValue("$at", sample.RecordedAt.ToUnixTimeMilliseconds());
                command.Parameters.AddWithValue("$pct", sample.Percentage);
                command.Parameters.AddWithValue("$charging", sample.IsCharging ? 1 : 0);
                command.ExecuteNonQuery();
                return null;
            });
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<BatterySample?> GetLatestAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            var connection = OpenConnection(createIfMissing: false);
            if (connection is null)
            {
                return null;
            }

            return Execute<BatterySample?>(connection, command =>
            {
                command.CommandText =
                    "SELECT device_id, recorded_at, percentage, is_charging FROM battery_samples " +
                    "WHERE device_id = $id ORDER BY recorded_at DESC, id DESC LIMIT 1";
                command.Parameters.AddWithValue("$id", deviceId);
                using var reader = command.ExecuteReader();
                return reader.Read() ? ReadSample(reader) : null;
            });
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<BatterySample>> GetSamplesAsync(
        string deviceId,
        DateTimeOffset since,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            var connection = OpenConnection(createIfMissing: false);
            if (connection is null)
            {
                return [];
            }

            return Execute<IReadOnlyList<BatterySample>>(connection, command =>
            {
                command.CommandText =
                    "SELECT device_id, recorded_at, percentage, is_charging FROM battery_samples " +
                    "WHERE device_id = $id AND recorded_at >= $since ORDER BY recorded_at, id";
                command.Parameters.AddWithValue("$id", deviceId);
                command.Parameters.AddWithValue("$since", since.ToUnixTimeMilliseconds());
                var samples = new List<BatterySample>();
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    samples.Add(ReadSample(reader));
                }

                return samples;
            });
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task PruneAsync(DateTimeOffset olderThan, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            var connection = OpenConnection(createIfMissing: false);
            if (connection is null)
            {
                return;
            }

            Execute<object?>(connection, command =>
            {
                command.CommandText = "DELETE FROM battery_samples WHERE recorded_at < $before";
                command.Parameters.AddWithValue("$before", olderThan.ToUnixTimeMilliseconds());
                command.ExecuteNonQuery();
                return null;
            });
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DeleteAllAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            CloseConnection();

            Exception? failure = null;
            foreach (var path in DatabaseFiles())
            {
                try
                {
                    File.Delete(path);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    failure ??= exception;
                }
            }

            // A later write starts over, even after an earlier failure made the store unavailable.
            _unavailable = false;
            if (failure is not null)
            {
                throw failure as IOException ?? new IOException(failure.Message, failure);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CloseConnection();
        }
        finally
        {
            _gate.Release();
        }
    }

    private string[] DatabaseFiles() => [_path, _path + "-wal", _path + "-shm", _path + "-journal"];

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    /// <summary>Returns the open connection, opening it when needed. Null when there is nothing to read or the store is unavailable.</summary>
    private SqliteConnection? OpenConnection(bool createIfMissing)
    {
        if (_connection is not null)
        {
            return _connection;
        }

        if (_unavailable || (!createIfMissing && !File.Exists(_path)))
        {
            return null;
        }

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                _connection = OpenAndMigrate();
                return _connection;
            }
            catch (SqliteException exception) when (attempt == 0 && exception.SqliteErrorCode is SqliteCorrupt or SqliteNotADatabase)
            {
                _log.Log(BatterioLogLevel.Warning,
                    $"The analytics database '{_path}' is damaged; it is deleted and created again.", exception);
                try
                {
                    foreach (var path in DatabaseFiles())
                    {
                        File.Delete(path);
                    }
                }
                catch (Exception deleteException) when (deleteException is IOException or UnauthorizedAccessException)
                {
                    MarkUnavailable(deleteException);
                    return null;
                }

                if (!createIfMissing)
                {
                    return null;
                }
            }
            catch (Exception exception) when (exception is SqliteException or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                MarkUnavailable(exception);
                return null;
            }
        }
    }

    private void MarkUnavailable(Exception exception)
    {
        _unavailable = true;
        _log.Log(BatterioLogLevel.Warning,
            $"The analytics database '{_path}' cannot be used; analytics is paused until Batterio restarts.", exception);
    }

    private SqliteConnection OpenAndMigrate()
    {
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString());
        try
        {
            connection.Open();
            using (var pragmas = connection.CreateCommand())
            {
                pragmas.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA busy_timeout=2000;";
                pragmas.ExecuteNonQuery();
            }

            Migrate(connection);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static void Migrate(SqliteConnection connection)
    {
        long version;
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "PRAGMA user_version";
            version = Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        // A higher version was written by a newer build after a downgrade. Migrations are additive, so it is used as it is.
        while (version < CurrentSchemaVersion)
        {
            using var transaction = connection.BeginTransaction();
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = version switch
            {
                0 =>
                    """
                    CREATE TABLE IF NOT EXISTS battery_samples (
                        id          INTEGER PRIMARY KEY,
                        device_id   TEXT    NOT NULL COLLATE NOCASE,
                        recorded_at INTEGER NOT NULL,
                        percentage  INTEGER NOT NULL CHECK (percentage BETWEEN 0 AND 100),
                        is_charging INTEGER NOT NULL CHECK (is_charging IN (0, 1)));
                    CREATE INDEX IF NOT EXISTS ix_battery_samples_device_time ON battery_samples(device_id, recorded_at);
                    PRAGMA user_version = 1;
                    """,
                _ => throw new InvalidOperationException($"No migration from analytics schema version {version}.")
            };
            command.ExecuteNonQuery();
            transaction.Commit();
            version++;
        }
    }

    /// <summary>Runs a statement. A failure drops the connection, so the next call opens a fresh one, and is rethrown.</summary>
    private T Execute<T>(SqliteConnection connection, Func<SqliteCommand, T> action)
    {
        try
        {
            using var command = connection.CreateCommand();
            return action(command);
        }
        catch (SqliteException)
        {
            CloseConnection();
            throw;
        }
    }

    private void CloseConnection()
    {
        var connection = _connection;
        _connection = null;
        connection?.Dispose();
    }

    private static BatterySample ReadSample(SqliteDataReader reader) => new(
        reader.GetString(0),
        DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1)),
        reader.GetInt32(2),
        reader.GetInt32(3) != 0);
}
