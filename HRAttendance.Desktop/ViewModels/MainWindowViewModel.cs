using System.Collections.ObjectModel;
using Avalonia.Threading;
using HRAttendance.Desktop.Models;
using HRAttendance.Desktop.Services;
using HRAttendance.Desktop.Services.IdleDetection;

namespace HRAttendance.Desktop.ViewModels;

public sealed class MainWindowViewModel : ViewModelBase
{
    private readonly LocalSyncStore _store;
    private readonly DesktopApiClient _api;
    private readonly WorkSessionTracker _tracker;
    private readonly IIdleDetector _idleDetector;
    private readonly AppConfig _config;

    private AuthSession? _session;
    private bool _isLoggedIn;
    private bool _isBusy;
    private string _apiBaseUrl;
    private string _identifier = string.Empty;
    private string _password = string.Empty;
    private string _organizationInput = string.Empty;
    private string _errorMessage = string.Empty;
    private string _statusMessage = string.Empty;

    public MainWindowViewModel(
        LocalSyncStore store,
        DesktopApiClient api,
        WorkSessionTracker tracker,
        IIdleDetector idleDetector,
        AppConfig config)
    {
        _store = store;
        _api = api;
        _tracker = tracker;
        _idleDetector = idleDetector;
        _config = config;
        _apiBaseUrl = config.ApiBaseUrl;

        LoginCommand = new RelayCommand(LoginAsync);
        ResumeWorkCommand = new RelayCommand(() => _tracker.StartWorkAsync());
        ToggleBreakCommand = new RelayCommand(() => _tracker.ToggleBreakAsync());
        ClockOutCommand = new RelayCommand(() => _tracker.ClockOutAsync());
        SyncNowCommand = new RelayCommand(SyncAndRefreshHistoryAsync);
        LogoutCommand = new RelayCommand(LogoutAsync);

        _tracker.StateChanged += () => Dispatcher.UIThread.Post(RefreshTrackerBindings);
    }

    public ObservableCollection<DesktopWorkSummaryDto> HistoryItems { get; } = new();

    public RelayCommand LoginCommand { get; }
    public RelayCommand ResumeWorkCommand { get; }
    public RelayCommand ToggleBreakCommand { get; }
    public RelayCommand ClockOutCommand { get; }
    public RelayCommand SyncNowCommand { get; }
    public RelayCommand LogoutCommand { get; }

    public bool IsLoggedIn
    {
        get => _isLoggedIn;
        private set
        {
            if (SetField(ref _isLoggedIn, value))
                OnPropertyChanged(nameof(IsLoggedOut));
        }
    }

    public bool IsLoggedOut => !IsLoggedIn;

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetField(ref _isBusy, value);
    }

    public string ApiBaseUrl
    {
        get => _apiBaseUrl;
        set => SetField(ref _apiBaseUrl, value);
    }

    public string Identifier
    {
        get => _identifier;
        set => SetField(ref _identifier, value);
    }

    public string Password
    {
        get => _password;
        set => SetField(ref _password, value);
    }

    public string OrganizationInput
    {
        get => _organizationInput;
        set => SetField(ref _organizationInput, value);
    }

    public string ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetField(ref _errorMessage, value))
                OnPropertyChanged(nameof(HasError));
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetField(ref _statusMessage, value);
    }

    public string OrganizationDisplay => _session == null
        ? "-"
        : $"{_session.Organization.OrganizationName} (Org #{_session.Organization.OrganizationId})";

    public string EmployeeNameDisplay => _session?.Employee.FullName ?? "-";
    public string EmployeeMetaDisplay => _session == null
        ? "-"
        : $"{_session.Employee.EmployeeCode} • {_session.Employee.Department} • {_session.Employee.Designation}";

    public string EmployeeEmailDisplay => _session?.Employee.Email ?? "-";
    public string PlatformDisplay => $"{_idleDetector.PlatformName} ({Environment.MachineName})";

    public string CurrentStateDisplay => _tracker.CurrentState switch
    {
        "Working" => "Working (Active)",
        "OnBreak" => "On Break",
        "Idle" => "Paused (Idle 5m+)",
        "ClockedOut" => "Clocked Out",
        _ => "Logged Out"
    };

    public string StateBadgeColor => _tracker.CurrentState switch
    {
        "Working" => "#16A34A",
        "OnBreak" => "#D97706",
        "Idle" => "#EA580C",
        "ClockedOut" => "#475569",
        _ => "#64748B"
    };

    public string BreakButtonLabel => _tracker.CurrentState == "OnBreak" ? "End Break" : "Start Break";
    public string ActiveTimeDisplay => DesktopWorkSummaryDto.FormatDuration(_tracker.ActiveSeconds);
    public string BreakTimeDisplay => DesktopWorkSummaryDto.FormatDuration(_tracker.BreakSeconds);
    public string IdleTimeDisplay => DesktopWorkSummaryDto.FormatDuration(_tracker.IdleSeconds);
    public string TotalTimeDisplay => DesktopWorkSummaryDto.FormatDuration(_tracker.ActiveSeconds + _tracker.BreakSeconds + _tracker.IdleSeconds);
    public string SystemIdleDisplay => $"{(int)_tracker.CurrentSystemIdle.TotalSeconds}s (Threshold: {_tracker.IdleThresholdSeconds}s)";
    public string SyncStatusDisplay => _tracker.IsOnline
        ? $"Online • Auto-sync: {Math.Max(1, _config.SyncIntervalSeconds / 60)}m • Pending: {_tracker.PendingSyncCount} • Last sync: {(_tracker.LastSyncedLocal.HasValue ? _tracker.LastSyncedLocal.Value.ToString("hh:mm:ss tt") : "Just now")}"
        : $"Offline Mode • Queued locally: {_tracker.PendingSyncCount} event(s)";

    public bool CanResumeWork => _tracker.CurrentState != "Working";
    public bool CanToggleBreak => _tracker.CurrentState == "Working" || _tracker.CurrentState == "OnBreak" || _tracker.CurrentState == "Idle";
    public bool CanClockOut => _tracker.CurrentState != "ClockedOut" && _tracker.CurrentState != "LoggedOut";

    public async Task TryRestoreSessionAsync()
    {
        var saved = await _store.LoadSessionAsync();
        if (saved == null || string.IsNullOrWhiteSpace(saved.Token) || saved.ExpiresUtc <= DateTime.UtcNow)
        {
            IsLoggedIn = false;
            return;
        }

        _session = saved;
        _api.SetToken(saved.Token);
        var serverToday = await _api.GetTodaySummaryAsync();
        await _tracker.InitializeForSessionAsync(saved, serverToday);
        IsLoggedIn = true;
        RefreshProfileBindings();
        RefreshTrackerBindings();
        await LoadHistoryAsync();
    }

    private async Task LoginAsync()
    {
        ErrorMessage = string.Empty;
        StatusMessage = string.Empty;

        if (string.IsNullOrWhiteSpace(Identifier) || string.IsNullOrWhiteSpace(Password))
        {
            ErrorMessage = "Please enter your Email / Employee Code and Password.";
            return;
        }

        IsBusy = true;
        try
        {
            _api.UpdateBaseUrl(ApiBaseUrl);
            var req = new DesktopLoginRequest
            {
                Identifier = Identifier.Trim(),
                Password = Password,
                Organization = string.IsNullOrWhiteSpace(OrganizationInput) ? null : OrganizationInput.Trim(),
                DeviceName = Environment.MachineName,
                OsPlatform = _idleDetector.PlatformName,
                AppVersion = "1.0.0"
            };

            var (ok, error, resp) = await _api.LoginAsync(req);
            if (!ok || resp == null)
            {
                ErrorMessage = error;
                return;
            }

            _session = new AuthSession
            {
                Token = resp.Token,
                ExpiresUtc = resp.ExpiresUtc,
                DefaultIdleThresholdSeconds = resp.DefaultIdleThresholdSeconds,
                Organization = resp.Organization,
                Employee = resp.Employee
            };

            await _store.SaveSessionAsync(_session);
            await _tracker.InitializeForSessionAsync(_session, resp.TodaySummary);

            Password = string.Empty;
            IsLoggedIn = true;
            StatusMessage = $"Signed in to {resp.Organization.OrganizationName}.";
            RefreshProfileBindings();
            RefreshTrackerBindings();
            await LoadHistoryAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task SyncAndRefreshHistoryAsync()
    {
        if (!IsLoggedIn) return;
        var ok = await _tracker.SyncNowAsync();
        StatusMessage = ok
            ? $"Synced successfully at {TimeHelper.NowIst:hh:mm:ss tt}."
            : "API unreachable — events safely queued offline in SQLite.";
        if (ok)
        {
            await LoadHistoryAsync();
        }
    }

    private async Task LoadHistoryAsync()
    {
        if (_session == null) return;
        var to = TimeHelper.TodayIst;
        var from = to.AddDays(-14);
        var items = await _api.GetHistoryAsync(from, to);
        HistoryItems.Clear();
        foreach (var item in items)
        {
            HistoryItems.Add(item);
        }
    }

    public async Task LogoutAsync()
    {
        IsBusy = true;
        try
        {
            await _tracker.LogoutAsync();
            _session = null;
            HistoryItems.Clear();
            IsLoggedIn = false;
            StatusMessage = "Logged out and pending logs synced.";
            RefreshProfileBindings();
            RefreshTrackerBindings();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void RefreshProfileBindings()
    {
        OnPropertyChanged(nameof(OrganizationDisplay));
        OnPropertyChanged(nameof(EmployeeNameDisplay));
        OnPropertyChanged(nameof(EmployeeMetaDisplay));
        OnPropertyChanged(nameof(EmployeeEmailDisplay));
    }

    private void RefreshTrackerBindings()
    {
        OnPropertyChanged(nameof(CurrentStateDisplay));
        OnPropertyChanged(nameof(StateBadgeColor));
        OnPropertyChanged(nameof(BreakButtonLabel));
        OnPropertyChanged(nameof(ActiveTimeDisplay));
        OnPropertyChanged(nameof(BreakTimeDisplay));
        OnPropertyChanged(nameof(IdleTimeDisplay));
        OnPropertyChanged(nameof(TotalTimeDisplay));
        OnPropertyChanged(nameof(SystemIdleDisplay));
        OnPropertyChanged(nameof(SyncStatusDisplay));
        OnPropertyChanged(nameof(CanResumeWork));
        OnPropertyChanged(nameof(CanToggleBreak));
        OnPropertyChanged(nameof(CanClockOut));
    }
}
