using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using HRAttendance.Desktop.Models;
using HRAttendance.Desktop.Services;
using HRAttendance.Desktop.Services.IdleDetection;
using HRAttendance.Desktop.ViewModels;
using HRAttendance.Desktop.Views;

namespace HRAttendance.Desktop;

public partial class App : Application
{
    private WorkSessionTracker? _tracker;
    private MainWindow? _mainWindow;
    private MainWindowViewModel? _vm;
    private TrayIcon? _trayIcon;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override async void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            var config = AppConfig.Load();
            var store = new LocalSyncStore();
            var api = new DesktopApiClient(config.ApiBaseUrl);
            var idleDetector = IdleDetectorFactory.Create();
            _tracker = new WorkSessionTracker(store, api, idleDetector, config);

            _vm = new MainWindowViewModel(store, api, _tracker, idleDetector, config);
            _mainWindow = new MainWindow { DataContext = _vm };
            desktop.MainWindow = _mainWindow;

            SetupTrayIcon(desktop);
            _mainWindow.Show();

            await _vm.TryRestoreSessionAsync();
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void SetupTrayIcon(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var menu = new NativeMenu();

        var openItem = new NativeMenuItem("Open HR Attendance");
        openItem.Click += (_, _) => ShowMainWindow();

        var breakItem = new NativeMenuItem("Start / End Break");
        breakItem.Click += async (_, _) =>
        {
            if (_tracker != null && _vm?.IsLoggedIn == true)
                await _tracker.ToggleBreakAsync();
        };

        var syncItem = new NativeMenuItem("Sync Now");
        syncItem.Click += async (_, _) =>
        {
            if (_vm != null && _vm.IsLoggedIn)
                await _vm.SyncAndRefreshHistoryAsync();
        };

        var logoutItem = new NativeMenuItem("Logout");
        logoutItem.Click += async (_, _) =>
        {
            if (_vm != null && _vm.IsLoggedIn)
            {
                await _vm.LogoutAsync();
                ShowMainWindow();
            }
        };

        var exitItem = new NativeMenuItem("Exit");
        exitItem.Click += async (_, _) =>
        {
            if (_tracker != null && _vm?.IsLoggedIn == true)
            {
                await _tracker.SyncNowAsync();
            }
            if (_mainWindow != null)
            {
                _mainWindow.AllowClose = true;
            }
            _trayIcon?.Dispose();
            _tracker?.Dispose();
            desktop.Shutdown();
        };

        menu.Items.Add(openItem);
        menu.Items.Add(breakItem);
        menu.Items.Add(syncItem);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(logoutItem);
        menu.Items.Add(exitItem);

        _trayIcon = new TrayIcon
        {
            ToolTipText = "HR Attendance Desktop Tracker",
            Icon = CreateDefaultTrayIcon(),
            Menu = menu,
            IsVisible = true
        };
        _trayIcon.Clicked += (_, _) => ShowMainWindow();
    }

    private void ShowMainWindow()
    {
        if (_mainWindow == null) return;
        _mainWindow.Show();
        _mainWindow.WindowState = WindowState.Normal;
        _mainWindow.Activate();
    }

    private static WindowIcon CreateDefaultTrayIcon()
    {
        // Minimal valid 16x16 32bpp RGBA BMP wrapped in ICO container (zero external asset file dependency)
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);

        // ICO header
        bw.Write((ushort)0);
        bw.Write((ushort)1);
        bw.Write((ushort)1);

        const int width = 16;
        const int height = 16;
        const int pixelBytes = width * height * 4;
        const int maskBytes = width * height / 8;
        const int dibSize = 40 + pixelBytes + maskBytes;

        // ICONDIRENTRY
        bw.Write((byte)width);
        bw.Write((byte)height);
        bw.Write((byte)0);
        bw.Write((byte)0);
        bw.Write((ushort)1);
        bw.Write((ushort)32);
        bw.Write((uint)dibSize);
        bw.Write((uint)22);

        // BITMAPINFOHEADER
        bw.Write((uint)40);
        bw.Write((int)width);
        bw.Write((int)(height * 2));
        bw.Write((ushort)1);
        bw.Write((ushort)32);
        bw.Write((uint)0);
        bw.Write((uint)pixelBytes);
        bw.Write(0);
        bw.Write(0);
        bw.Write((uint)0);
        bw.Write((uint)0);

        // Indigo rounded square (#4F46E5) in BGRA
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                bool corner = (x == 0 || x == 15) && (y == 0 || y == 15);
                if (corner)
                {
                    bw.Write((byte)0); bw.Write((byte)0); bw.Write((byte)0); bw.Write((byte)0);
                }
                else
                {
                    bw.Write((byte)0xE5); // B
                    bw.Write((byte)0x46); // G
                    bw.Write((byte)0x4F); // R
                    bw.Write((byte)0xFF); // A
                }
            }
        }

        // AND mask
        for (int i = 0; i < maskBytes; i++) bw.Write((byte)0);

        ms.Position = 0;
        return new WindowIcon(ms);
    }
}
