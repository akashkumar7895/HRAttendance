using HRAttendance.Desktop.Models;
using HRAttendance.Desktop.Services.IdleDetection;

namespace HRAttendance.Desktop.Services;

public sealed class WorkSessionTracker : IDisposable
{
    private readonly LocalSyncStore _store;
    private readonly DesktopApiClient _api;
    private readonly IIdleDetector _idleDetector;
    private readonly AppConfig _config;
    private readonly SemaphoreSlim _syncLock = new(1, 1);
    private readonly SemaphoreSlim _tickLock = new(1, 1);

    private System.Timers.Timer? _tickTimer;
    private AuthSession? _session;
    private DateTime _activeDate = TimeHelper.TodayIst;

    private int _unsentActiveDelta;
    private int _unsentBreakDelta;
    private int _unsentIdleDelta;
    private int _secondsSinceLastLocalSave;
    private int _secondsSinceLastSync;

    public string CurrentState { get; private set; } = "LoggedOut";
    public int ActiveSeconds { get; private set; }
    public int BreakSeconds { get; private set; }
    public int IdleSeconds { get; private set; }
    public int PendingSyncCount { get; private set; }
    public bool IsOnline { get; private set; } = true;
    public DateTime? LastSyncedLocal { get; private set; }
    public TimeSpan CurrentSystemIdle { get; private set; }
    public int IdleThresholdSeconds { get; set; }

    public event Action? StateChanged;

    public WorkSessionTracker(LocalSyncStore store, DesktopApiClient api, IIdleDetector idleDetector, AppConfig config)
    {
        _store = store;
        _api = api;
        _idleDetector = idleDetector;
        _config = config;
        IdleThresholdSeconds = Math.Max(10, config.IdleThresholdSeconds);
    }

    public async Task InitializeForSessionAsync(AuthSession session, DesktopWorkSummaryDto? serverToday)
    {
        _session = session;
        _api.SetToken(session.Token);
        _activeDate = TimeHelper.TodayIst;
        if (session.DefaultIdleThresholdSeconds > 0)
        {
            IdleThresholdSeconds = Math.Max(10, session.DefaultIdleThresholdSeconds);
        }

        var local = await _store.LoadDailyTotalsAsync(session.Organization.OrganizationId, session.Employee.EmployeeId, _activeDate);
        ActiveSeconds = Math.Max(serverToday?.ActiveSeconds ?? 0, local?.ActiveSeconds ?? 0);
        BreakSeconds = Math.Max(serverToday?.BreakSeconds ?? 0, local?.BreakSeconds ?? 0);
        IdleSeconds = Math.Max(serverToday?.IdleSeconds ?? 0, local?.IdleSeconds ?? 0);

        CurrentState = "Working";
        _unsentActiveDelta = 0;
        _unsentBreakDelta = 0;
        _unsentIdleDelta = 0;
        _secondsSinceLastSync = 0;

        await EnqueueStateEventAsync("Login", $"Logged in on {_idleDetector.PlatformName} ({Environment.MachineName})");
        await PersistLocalTotalsAsync();

        PendingSyncCount = await _store.GetPendingCountAsync(session.Organization.OrganizationId, session.Employee.EmployeeId);

        StartTimer();
        StateChanged?.Invoke();

        _ = SyncNowAsync();
    }

    private void StartTimer()
    {
        _tickTimer?.Stop();
        _tickTimer?.Dispose();
        _tickTimer = new System.Timers.Timer(1000);
        _tickTimer.AutoReset = true;
        _tickTimer.Elapsed += async (_, _) => await OnTickAsync();
        _tickTimer.Start();
    }

    private async Task OnTickAsync()
    {
        if (_session == null) return;
        if (!_tickLock.Wait(0)) return;

        try
        {
            var today = TimeHelper.TodayIst;
            if (today != _activeDate)
            {
                await FlushAccumulatorEventAsync("Heartbeat", "Day rollover");
                _activeDate = today;
                ActiveSeconds = 0;
                BreakSeconds = 0;
                IdleSeconds = 0;
            }

            CurrentSystemIdle = _idleDetector.GetIdleTime();

            if (CurrentState == "Working")
            {
                if (CurrentSystemIdle.TotalSeconds >= IdleThresholdSeconds)
                {
                    await FlushAccumulatorEventAsync("Heartbeat", null);
                    CurrentState = "Idle";
                    await EnqueueStateEventAsync("IdleStart", $"No input for {(int)CurrentSystemIdle.TotalSeconds}s");
                    IdleSeconds++;
                    _unsentIdleDelta++;
                    await PersistLocalTotalsAsync();
                }
                else
                {
                    ActiveSeconds++;
                    _unsentActiveDelta++;
                }
            }
            else if (CurrentState == "Idle")
            {
                if (CurrentSystemIdle.TotalSeconds < 5)
                {
                    await FlushAccumulatorEventAsync("IdleEnd", "User input resumed");
                    CurrentState = "Working";
                    ActiveSeconds++;
                    _unsentActiveDelta++;
                    await PersistLocalTotalsAsync();
                }
                else
                {
                    IdleSeconds++;
                    _unsentIdleDelta++;
                }
            }
            else if (CurrentState == "OnBreak")
            {
                BreakSeconds++;
                _unsentBreakDelta++;
            }

            _secondsSinceLastLocalSave++;
            if (_secondsSinceLastLocalSave >= 5)
            {
                _secondsSinceLastLocalSave = 0;
                await PersistLocalTotalsAsync();
            }

            _secondsSinceLastSync++;
            if (_secondsSinceLastSync >= Math.Max(10, _config.SyncIntervalSeconds))
            {
                _secondsSinceLastSync = 0;
                await FlushAccumulatorEventAsync("Heartbeat", null);
                _ = Task.Run(SyncNowAsync);
            }

            StateChanged?.Invoke();
        }
        finally
        {
            _tickLock.Release();
        }
    }

    public async Task StartWorkAsync()
    {
        if (_session == null || CurrentState == "Working") return;
        await FlushAccumulatorEventAsync("Heartbeat", null);
        var prev = CurrentState;
        CurrentState = "Working";
        await EnqueueStateEventAsync(prev == "OnBreak" ? "BreakEnd" : "Working", "Work resumed");
        await PersistLocalTotalsAsync();
        StateChanged?.Invoke();
        await SyncNowAsync();
    }

    public async Task ToggleBreakAsync()
    {
        if (_session == null) return;
        await FlushAccumulatorEventAsync("Heartbeat", null);
        if (CurrentState == "OnBreak")
        {
            CurrentState = "Working";
            await EnqueueStateEventAsync("BreakEnd", "Break ended");
        }
        else if (CurrentState == "Working" || CurrentState == "Idle")
        {
            CurrentState = "OnBreak";
            await EnqueueStateEventAsync("BreakStart", "Break started");
        }
        await PersistLocalTotalsAsync();
        StateChanged?.Invoke();
        await SyncNowAsync();
    }

    public async Task ClockOutAsync()
    {
        if (_session == null || CurrentState == "ClockedOut") return;
        await FlushAccumulatorEventAsync("Heartbeat", null);
        CurrentState = "ClockedOut";
        await EnqueueStateEventAsync("ClockOut", "Clocked out from desktop app");
        await PersistLocalTotalsAsync();
        StateChanged?.Invoke();
        await SyncNowAsync();
    }

    public async Task<bool> SyncNowAsync()
    {
        if (_session == null) return false;

        await _syncLock.WaitAsync();
        try
        {
            await FlushAccumulatorEventAsync("Heartbeat", null);

            var orgId = _session.Organization.OrganizationId;
            var empId = _session.Employee.EmployeeId;

            while (true)
            {
                var pending = await _store.GetPendingEventsAsync(orgId, empId, 50);
                if (pending.Count == 0)
                {
                    PendingSyncCount = 0;
                    IsOnline = true;
                    StateChanged?.Invoke();
                    return true;
                }

                var req = new DesktopSyncBatchRequest
                {
                    DeviceName = Environment.MachineName,
                    Events = pending.Select(p => new DesktopSyncEventDto
                    {
                        ClientEventId = p.ClientEventId,
                        EventType = p.EventType,
                        EventTimestampLocal = p.EventTimestampLocal,
                        ActiveDeltaSeconds = p.ActiveDeltaSeconds,
                        BreakDeltaSeconds = p.BreakDeltaSeconds,
                        IdleDeltaSeconds = p.IdleDeltaSeconds,
                        Notes = p.Notes
                    }).ToList()
                };

                var (ok, resp) = await _api.SyncBatchAsync(req);
                if (!ok || resp == null)
                {
                    IsOnline = false;
                    PendingSyncCount = await _store.GetPendingCountAsync(orgId, empId);
                    StateChanged?.Invoke();
                    return false;
                }

                await _store.MarkSyncedAsync(pending.Select(p => p.Id));
                IsOnline = true;
                LastSyncedLocal = TimeHelper.NowIst;
                _secondsSinceLastSync = 0;
                PendingSyncCount = await _store.GetPendingCountAsync(orgId, empId);

                if (pending.Count < 50) break;
            }

            StateChanged?.Invoke();
            return true;
        }
        finally
        {
            _syncLock.Release();
        }
    }

    public async Task LogoutAsync()
    {
        _tickTimer?.Stop();
        _tickTimer?.Dispose();
        _tickTimer = null;

        if (_session != null)
        {
            await FlushAccumulatorEventAsync("Heartbeat", null);
            CurrentState = "LoggedOut";
            await EnqueueStateEventAsync("Logout", "User logged out from desktop app");
            await PersistLocalTotalsAsync();

            var pending = await _store.GetPendingEventsAsync(_session.Organization.OrganizationId, _session.Employee.EmployeeId, 100);
            var dtoList = pending.Select(p => new DesktopSyncEventDto
            {
                ClientEventId = p.ClientEventId,
                EventType = p.EventType,
                EventTimestampLocal = p.EventTimestampLocal,
                ActiveDeltaSeconds = p.ActiveDeltaSeconds,
                BreakDeltaSeconds = p.BreakDeltaSeconds,
                IdleDeltaSeconds = p.IdleDeltaSeconds,
                Notes = p.Notes
            }).ToList();

            var loggedOut = await _api.LogoutAsync(new DesktopLogoutRequest
            {
                DeviceName = Environment.MachineName,
                PendingEvents = dtoList
            });

            if (loggedOut && pending.Count > 0)
            {
                await _store.MarkSyncedAsync(pending.Select(p => p.Id));
            }

            await _store.ClearSessionAsync();
            _session = null;
        }

        ActiveSeconds = 0;
        BreakSeconds = 0;
        IdleSeconds = 0;
        PendingSyncCount = 0;
        StateChanged?.Invoke();
    }

    private async Task FlushAccumulatorEventAsync(string eventType, string? notes)
    {
        if (_session == null) return;
        if (_unsentActiveDelta == 0 && _unsentBreakDelta == 0 && _unsentIdleDelta == 0 && eventType == "Heartbeat")
            return;

        var act = _unsentActiveDelta;
        var brk = _unsentBreakDelta;
        var idl = _unsentIdleDelta;
        _unsentActiveDelta = 0;
        _unsentBreakDelta = 0;
        _unsentIdleDelta = 0;

        await _store.EnqueueEventAsync(new QueuedSyncEvent
        {
            ClientEventId = Guid.NewGuid().ToString("N"),
            OrganizationId = _session.Organization.OrganizationId,
            EmployeeId = _session.Employee.EmployeeId,
            EventType = eventType,
            EventTimestampLocal = TimeHelper.NowIst,
            ActiveDeltaSeconds = act,
            BreakDeltaSeconds = brk,
            IdleDeltaSeconds = idl,
            Notes = notes
        });

        PendingSyncCount = await _store.GetPendingCountAsync(_session.Organization.OrganizationId, _session.Employee.EmployeeId);
    }

    private async Task EnqueueStateEventAsync(string eventType, string? notes)
    {
        if (_session == null) return;
        await _store.EnqueueEventAsync(new QueuedSyncEvent
        {
            ClientEventId = Guid.NewGuid().ToString("N"),
            OrganizationId = _session.Organization.OrganizationId,
            EmployeeId = _session.Employee.EmployeeId,
            EventType = eventType,
            EventTimestampLocal = TimeHelper.NowIst,
            ActiveDeltaSeconds = 0,
            BreakDeltaSeconds = 0,
            IdleDeltaSeconds = 0,
            Notes = notes
        });
    }

    private async Task PersistLocalTotalsAsync()
    {
        if (_session == null) return;
        await _store.SaveDailyTotalsAsync(
            _session.Organization.OrganizationId,
            _session.Employee.EmployeeId,
            _activeDate,
            ActiveSeconds,
            BreakSeconds,
            IdleSeconds,
            CurrentState);
    }

    public void Dispose()
    {
        _tickTimer?.Stop();
        _tickTimer?.Dispose();
        _tickLock.Dispose();
        _syncLock.Dispose();
    }
}
