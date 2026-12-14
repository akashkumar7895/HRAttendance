using System.Text.Json;
using HRAttendance.Desktop.Models;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace HRAttendance.Desktop.Services;

public sealed class LocalSyncStore
{
    private readonly string _connectionString;
    private readonly SemaphoreSlim _dbLock = new(1, 1);

    public LocalSyncStore()
    {
        Batteries_V2.Init();
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var folder = Path.Combine(appData, "HRAttendance.Desktop");
        Directory.CreateDirectory(folder);
        var dbPath = Path.Combine(folder, "sync.db");
        _connectionString = $"Data Source={dbPath}";
        InitializeSchema();
    }

    private void InitializeSchema()
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS AuthState (
                Id INTEGER PRIMARY KEY CHECK (Id = 1),
                SessionJson TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS SyncQueue (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                ClientEventId TEXT NOT NULL UNIQUE,
                OrganizationId INTEGER NOT NULL,
                EmployeeId INTEGER NOT NULL,
                EventType TEXT NOT NULL,
                EventTimestampLocal TEXT NOT NULL,
                ActiveDeltaSeconds INTEGER NOT NULL DEFAULT 0,
                BreakDeltaSeconds INTEGER NOT NULL DEFAULT 0,
                IdleDeltaSeconds INTEGER NOT NULL DEFAULT 0,
                Notes TEXT NULL,
                Synced INTEGER NOT NULL DEFAULT 0
            );

            CREATE INDEX IF NOT EXISTS IX_SyncQueue_Pending ON SyncQueue(OrganizationId, EmployeeId, Synced);

            CREATE TABLE IF NOT EXISTS DailyTotals (
                OrganizationId INTEGER NOT NULL,
                EmployeeId INTEGER NOT NULL,
                WorkDate TEXT NOT NULL,
                ActiveSeconds INTEGER NOT NULL DEFAULT 0,
                BreakSeconds INTEGER NOT NULL DEFAULT 0,
                IdleSeconds INTEGER NOT NULL DEFAULT 0,
                CurrentState TEXT NOT NULL DEFAULT 'LoggedOut',
                PRIMARY KEY (OrganizationId, EmployeeId, WorkDate)
            );
            """;
        cmd.ExecuteNonQuery();
    }

    public async Task SaveSessionAsync(AuthSession session)
    {
        await _dbLock.WaitAsync();
        try
        {
            var json = JsonSerializer.Serialize(session);
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO AuthState (Id, SessionJson) VALUES (1, $json)
                ON CONFLICT(Id) DO UPDATE SET SessionJson = excluded.SessionJson;
                """;
            cmd.Parameters.AddWithValue("$json", json);
            await cmd.ExecuteNonQueryAsync();
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task<AuthSession?> LoadSessionAsync()
    {
        await _dbLock.WaitAsync();
        try
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT SessionJson FROM AuthState WHERE Id = 1;";
            var result = await cmd.ExecuteScalarAsync() as string;
            if (string.IsNullOrWhiteSpace(result)) return null;
            return JsonSerializer.Deserialize<AuthSession>(result);
        }
        catch
        {
            return null;
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task ClearSessionAsync()
    {
        await _dbLock.WaitAsync();
        try
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM AuthState;";
            await cmd.ExecuteNonQueryAsync();
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task EnqueueEventAsync(QueuedSyncEvent ev)
    {
        await _dbLock.WaitAsync();
        try
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT OR IGNORE INTO SyncQueue
                    (ClientEventId, OrganizationId, EmployeeId, EventType, EventTimestampLocal, ActiveDeltaSeconds, BreakDeltaSeconds, IdleDeltaSeconds, Notes, Synced)
                VALUES
                    ($cid, $orgId, $empId, $type, $ts, $act, $brk, $idl, $notes, 0);
                """;
            cmd.Parameters.AddWithValue("$cid", ev.ClientEventId);
            cmd.Parameters.AddWithValue("$orgId", ev.OrganizationId);
            cmd.Parameters.AddWithValue("$empId", ev.EmployeeId);
            cmd.Parameters.AddWithValue("$type", ev.EventType);
            cmd.Parameters.AddWithValue("$ts", ev.EventTimestampLocal.ToString("O"));
            cmd.Parameters.AddWithValue("$act", Math.Max(0, ev.ActiveDeltaSeconds));
            cmd.Parameters.AddWithValue("$brk", Math.Max(0, ev.BreakDeltaSeconds));
            cmd.Parameters.AddWithValue("$idl", Math.Max(0, ev.IdleDeltaSeconds));
            cmd.Parameters.AddWithValue("$notes", (object?)ev.Notes ?? DBNull.Value);
            await cmd.ExecuteNonQueryAsync();
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task<List<QueuedSyncEvent>> GetPendingEventsAsync(int organizationId, int employeeId, int limit = 100)
    {
        await _dbLock.WaitAsync();
        try
        {
            var list = new List<QueuedSyncEvent>();
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT Id, ClientEventId, OrganizationId, EmployeeId, EventType, EventTimestampLocal, ActiveDeltaSeconds, BreakDeltaSeconds, IdleDeltaSeconds, Notes
                FROM SyncQueue
                WHERE OrganizationId = $orgId AND EmployeeId = $empId AND Synced = 0
                ORDER BY Id ASC
                LIMIT $lim;
                """;
            cmd.Parameters.AddWithValue("$orgId", organizationId);
            cmd.Parameters.AddWithValue("$empId", employeeId);
            cmd.Parameters.AddWithValue("$lim", limit);

            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                list.Add(new QueuedSyncEvent
                {
                    Id = reader.GetInt64(0),
                    ClientEventId = reader.GetString(1),
                    OrganizationId = reader.GetInt32(2),
                    EmployeeId = reader.GetInt32(3),
                    EventType = reader.GetString(4),
                    EventTimestampLocal = DateTime.TryParse(reader.GetString(5), out var dt) ? dt : TimeHelper.NowIst,
                    ActiveDeltaSeconds = reader.GetInt32(6),
                    BreakDeltaSeconds = reader.GetInt32(7),
                    IdleDeltaSeconds = reader.GetInt32(8),
                    Notes = reader.IsDBNull(9) ? null : reader.GetString(9)
                });
            }
            return list;
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task MarkSyncedAsync(IEnumerable<long> ids)
    {
        var idList = ids.ToList();
        if (idList.Count == 0) return;

        await _dbLock.WaitAsync();
        try
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync();
            await using var tx = conn.BeginTransaction();
            foreach (var id in idList)
            {
                await using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE SyncQueue SET Synced = 1 WHERE Id = $id;";
                cmd.Parameters.AddWithValue("$id", id);
                await cmd.ExecuteNonQueryAsync();
            }
            await tx.CommitAsync();
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task<int> GetPendingCountAsync(int organizationId, int employeeId)
    {
        await _dbLock.WaitAsync();
        try
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM SyncQueue WHERE OrganizationId = $orgId AND EmployeeId = $empId AND Synced = 0;";
            cmd.Parameters.AddWithValue("$orgId", organizationId);
            cmd.Parameters.AddWithValue("$empId", employeeId);
            var count = Convert.ToInt32(await cmd.ExecuteScalarAsync());
            return count;
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task SaveDailyTotalsAsync(int organizationId, int employeeId, DateTime workDate, int activeSeconds, int breakSeconds, int idleSeconds, string currentState)
    {
        await _dbLock.WaitAsync();
        try
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO DailyTotals (OrganizationId, EmployeeId, WorkDate, ActiveSeconds, BreakSeconds, IdleSeconds, CurrentState)
                VALUES ($orgId, $empId, $dt, $act, $brk, $idl, $state)
                ON CONFLICT(OrganizationId, EmployeeId, WorkDate) DO UPDATE SET
                    ActiveSeconds = excluded.ActiveSeconds,
                    BreakSeconds = excluded.BreakSeconds,
                    IdleSeconds = excluded.IdleSeconds,
                    CurrentState = excluded.CurrentState;
                """;
            cmd.Parameters.AddWithValue("$orgId", organizationId);
            cmd.Parameters.AddWithValue("$empId", employeeId);
            cmd.Parameters.AddWithValue("$dt", workDate.ToString("yyyy-MM-dd"));
            cmd.Parameters.AddWithValue("$act", Math.Max(0, activeSeconds));
            cmd.Parameters.AddWithValue("$brk", Math.Max(0, breakSeconds));
            cmd.Parameters.AddWithValue("$idl", Math.Max(0, idleSeconds));
            cmd.Parameters.AddWithValue("$state", currentState);
            await cmd.ExecuteNonQueryAsync();
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task<(int ActiveSeconds, int BreakSeconds, int IdleSeconds, string CurrentState)?> LoadDailyTotalsAsync(int organizationId, int employeeId, DateTime workDate)
    {
        await _dbLock.WaitAsync();
        try
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT ActiveSeconds, BreakSeconds, IdleSeconds, CurrentState
                FROM DailyTotals
                WHERE OrganizationId = $orgId AND EmployeeId = $empId AND WorkDate = $dt;
                """;
            cmd.Parameters.AddWithValue("$orgId", organizationId);
            cmd.Parameters.AddWithValue("$empId", employeeId);
            cmd.Parameters.AddWithValue("$dt", workDate.ToString("yyyy-MM-dd"));

            await using var reader = await cmd.ExecuteReaderAsync();
            if (await reader.ReadAsync())
            {
                return (reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetString(3));
            }
            return null;
        }
        finally
        {
            _dbLock.Release();
        }
    }
}
