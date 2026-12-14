# HRAttendance.Desktop (Avalonia .NET 9)

Cross-platform desktop time-tracking agent for **Windows** and **macOS** that connects to `HRAttendance.DesktopApi`, scoped by **Organization** and **logged-in Employee**.

## Key Features
- **Organization & Employee Auth**: Sign in with Email or Employee Code + Password (and optional Organization filter). Displays Organization Name/ID, Employee Code, Department, and Designation.
- **Active, Break & Idle Time Engine**: Tracks live `Working`, `OnBreak`, `Idle`, and `ClockedOut` states and persists daily totals locally.
- **Windows & macOS Idle Detection**:
  - **Windows**: `GetLastInputInfo` (`user32.dll`)
  - **macOS**: `CGEventSourceSecondsSinceLastEventType` (`CoreGraphics.framework`)
- **Offline Synchronization**: Local SQLite queue (`sync.db` in `LocalApplicationData/HRAttendance.Desktop`) buffers events when the API is unreachable and syncs idempotently (`ClientEventId`) when connectivity returns.
- **Background System Tray Operation**: Closing the window minimizes to the System Tray / Menu Bar with quick actions (`Open`, `Start / End Break`, `Sync Now`, `Logout`, `Exit`).
- **Logout**: Flushes pending offline events, revokes the session token on `HRAttendance.DesktopApi`, clears local auth state, and returns to login.

## Configuration (`appsettings.json`)
```json
{
  "ApiBaseUrl": "http://localhost:5150",
  "IdleThresholdSeconds": 300,
  "SyncIntervalSeconds": 300
}
```
> Tip: Set `"IdleThresholdSeconds": 10` during QA testing to verify automatic `Working -> Idle -> Working` transitions quickly.

## Run Locally
```powershell
dotnet restore
dotnet run
```

## Build & Sign Installers
- **Windows**: `.\scripts\publish-windows.ps1 -CertPfxPath "C:\path\cert.pfx" -CertPassword "secret"` (uses Inno Setup `iscc.exe` + `signtool.exe`).
- **macOS** (run on macOS): `SIGN_APP_IDENTITY="Developer ID Application: ..." SIGN_INSTALLER_IDENTITY="Developer ID Installer: ..." ./scripts/publish-macos.sh`
