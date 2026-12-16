using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace RealtimeSyncTool;

public sealed class RealtimeDeviceUser
{
    public string UserId { get; set; } = "";
    public string CardNo { get; set; } = "";
    public string Name { get; set; } = "";
}

public sealed class RealtimeDeviceLog
{
    public string UserId { get; set; } = "";
    public string PunchTime { get; set; } = "";
    public string Inout { get; set; } = "IN";
}

public sealed class RealtimePullResult
{
    public bool Ok { get; set; }
    public string DeviceSerial { get; set; } = "";
    public string DeviceTime { get; set; } = "";
    public int TotalOnDevice { get; set; }
    public List<RealtimeDeviceUser> Users { get; set; } = new();
    public List<RealtimeDeviceLog> Logs { get; set; } = new();
    public string? Error { get; set; }
}

/// <summary>
/// Direct P/Invoke wrapper for Realtime RS9W / FK / SBXPC biometric devices (SBXPCDLL64.dll / SBXPCDLL.dll).
/// Matches the exact read-only calls used in BiometricSdk/pull_fk.ps1.
/// </summary>
public static class RealtimeSdkClient
{
    private static readonly object SdkLock = new();
    private static bool _dllInitialized;
    private static bool _use64BitDll;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDllDirectory(string lpPathName);

    private static class Native64
    {
        private const string Dll = "SBXPCDLL64.dll";

        [DllImport(Dll, EntryPoint = "_DotNET", CallingConvention = CallingConvention.StdCall)]
        public static extern void DotNET();

        [DllImport(Dll, EntryPoint = "_ConnectTcpip", CallingConvention = CallingConvention.StdCall)]
        public static extern bool ConnectTcpip(int dwMachineNumber, [MarshalAs(UnmanagedType.BStr)] ref string lpszIPAddress, int dwPortNumber, int dwPassWord);

        [DllImport(Dll, EntryPoint = "_Disconnect", CallingConvention = CallingConvention.StdCall)]
        public static extern void Disconnect(int dwMachineNumber);

        [DllImport(Dll, EntryPoint = "_GetSerialNumber", CallingConvention = CallingConvention.StdCall)]
        public static extern bool GetSerialNumber(int dwMachineNumber, [MarshalAs(UnmanagedType.BStr)] out string lpszSerialNumber);

        [DllImport(Dll, EntryPoint = "_GetDeviceTime", CallingConvention = CallingConvention.StdCall)]
        public static extern bool GetDeviceTime(int dwMachineNumber, out int y, out int m, out int d, out int h, out int min, out int s, out int dow);

        [DllImport(Dll, EntryPoint = "_ReadAllUserID", CallingConvention = CallingConvention.StdCall)]
        public static extern bool ReadAllUserID(int dwMachineNumber);

        [DllImport(Dll, EntryPoint = "_GetAllUserID", CallingConvention = CallingConvention.StdCall)]
        public static extern bool GetAllUserID(int dwMachineNumber, out int enroll, out int eMach, out int backup, out int priv, out int enabled);

        [DllImport(Dll, EntryPoint = "_GetUserName1", CallingConvention = CallingConvention.StdCall)]
        public static extern bool GetUserName1(int dwMachineNumber, int enroll, [MarshalAs(UnmanagedType.BStr)] out string name);

        [DllImport(Dll, EntryPoint = "_ReadAllGLogData", CallingConvention = CallingConvention.StdCall)]
        public static extern bool ReadAllGLogData(int dwMachineNumber);

        [DllImport(Dll, EntryPoint = "_GetAllGLogData", CallingConvention = CallingConvention.StdCall)]
        public static extern bool GetAllGLogData(int dwMachineNumber, out int tMach, out int enroll, out int eMach, out int vmode, out int y, out int m, out int d, out int h, out int min, out int s);
    }

    private static class Native32
    {
        private const string Dll = "SBXPCDLL.dll";

        [DllImport(Dll, EntryPoint = "_DotNET", CallingConvention = CallingConvention.StdCall)]
        public static extern void DotNET();

        [DllImport(Dll, EntryPoint = "_ConnectTcpip", CallingConvention = CallingConvention.StdCall)]
        public static extern bool ConnectTcpip(int dwMachineNumber, [MarshalAs(UnmanagedType.BStr)] ref string lpszIPAddress, int dwPortNumber, int dwPassWord);

        [DllImport(Dll, EntryPoint = "_Disconnect", CallingConvention = CallingConvention.StdCall)]
        public static extern void Disconnect(int dwMachineNumber);

        [DllImport(Dll, EntryPoint = "_GetSerialNumber", CallingConvention = CallingConvention.StdCall)]
        public static extern bool GetSerialNumber(int dwMachineNumber, [MarshalAs(UnmanagedType.BStr)] out string lpszSerialNumber);

        [DllImport(Dll, EntryPoint = "_GetDeviceTime", CallingConvention = CallingConvention.StdCall)]
        public static extern bool GetDeviceTime(int dwMachineNumber, out int y, out int m, out int d, out int h, out int min, out int s, out int dow);

        [DllImport(Dll, EntryPoint = "_ReadAllUserID", CallingConvention = CallingConvention.StdCall)]
        public static extern bool ReadAllUserID(int dwMachineNumber);

        [DllImport(Dll, EntryPoint = "_GetAllUserID", CallingConvention = CallingConvention.StdCall)]
        public static extern bool GetAllUserID(int dwMachineNumber, out int enroll, out int eMach, out int backup, out int priv, out int enabled);

        [DllImport(Dll, EntryPoint = "_GetUserName1", CallingConvention = CallingConvention.StdCall)]
        public static extern bool GetUserName1(int dwMachineNumber, int enroll, [MarshalAs(UnmanagedType.BStr)] out string name);

        [DllImport(Dll, EntryPoint = "_ReadAllGLogData", CallingConvention = CallingConvention.StdCall)]
        public static extern bool ReadAllGLogData(int dwMachineNumber);

        [DllImport(Dll, EntryPoint = "_GetAllGLogData", CallingConvention = CallingConvention.StdCall)]
        public static extern bool GetAllGLogData(int dwMachineNumber, out int tMach, out int enroll, out int eMach, out int vmode, out int y, out int m, out int d, out int h, out int min, out int s);
    }

    private static string? ResolveSdkDirectory()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "sdk"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "HRAttendanceMVC", "BiometricSdk", "sdk")),
            @"C:\Program Files (x86)\Attendance Management System\AttendanceTracker11.9"
        };

        return candidates.FirstOrDefault(dir =>
            Directory.Exists(dir) &&
            (File.Exists(Path.Combine(dir, "SBXPCDLL64.dll")) || File.Exists(Path.Combine(dir, "SBXPCDLL.dll"))));
    }

    private static bool EnsureInitialized(out string? error)
    {
        if (!OperatingSystem.IsWindows())
        {
            error = "Realtime SDK requires Windows.";
            return false;
        }

        if (_dllInitialized)
        {
            error = null;
            return true;
        }

        var sdkDir = ResolveSdkDirectory();
        if (string.IsNullOrEmpty(sdkDir))
        {
            error = "Realtime SDK DLLs (SBXPCDLL64.dll / SBXPCDLL.dll) not found in sdk/.";
            return false;
        }

        try
        {
            SetDllDirectory(sdkDir);
        }
        catch { }

        var curPath = Environment.GetEnvironmentVariable("PATH") ?? "";
        if (!curPath.Contains(sdkDir, StringComparison.OrdinalIgnoreCase))
        {
            Environment.SetEnvironmentVariable("PATH", $"{sdkDir};{curPath}");
        }

        _use64BitDll = Environment.Is64BitProcess && File.Exists(Path.Combine(sdkDir, "SBXPCDLL64.dll"));
        if (_use64BitDll) Native64.DotNET();
        else Native32.DotNET();

        _dllInitialized = true;
        error = null;
        return true;
    }

    public static string NormalizeIp(string ip)
    {
        var parts = (ip ?? "").Trim().Split('.');
        return string.Join(".", parts.Select(p => int.TryParse(p, out var n) ? n.ToString() : p));
    }

    public static RealtimePullResult PullLogs(string ip, int port = 5005, int machineNo = 1, bool includeUsers = true, int maxLogs = 5000)
    {
        var cleanIp = NormalizeIp(ip);
        if (string.IsNullOrWhiteSpace(cleanIp))
        {
            return new RealtimePullResult { Ok = false, Error = "Machine IP is empty." };
        }

        lock (SdkLock)
        {
            try
            {
                if (!EnsureInitialized(out var initErr))
                {
                    return new RealtimePullResult { Ok = false, Error = initErr };
                }

                var ipRef = cleanIp;
                bool connected = _use64BitDll
                    ? Native64.ConnectTcpip(machineNo, ref ipRef, port, 0)
                    : Native32.ConnectTcpip(machineNo, ref ipRef, port, 0);

                if (!connected)
                {
                    return new RealtimePullResult
                    {
                        Ok = false,
                        Error = $"Cannot connect to {cleanIp}:{port} (check power / Wi-Fi / LAN)"
                    };
                }

                try
                {
                    string devSn = "";
                    if (_use64BitDll) Native64.GetSerialNumber(machineNo, out devSn);
                    else Native32.GetSerialNumber(machineNo, out devSn);
                    devSn = (devSn ?? "").Trim('\0', ' ');

                    int y = 0, m = 0, d = 0, h = 0, min = 0, s = 0, dow = 0;
                    bool gotTime = _use64BitDll
                        ? Native64.GetDeviceTime(machineNo, out y, out m, out d, out h, out min, out s, out dow)
                        : Native32.GetDeviceTime(machineNo, out y, out m, out d, out h, out min, out s, out dow);
                    string devTime = gotTime ? $"{y:D4}-{m:D2}-{d:D2} {h:D2}:{min:D2}:{s:D2}" : "";

                    var users = new List<RealtimeDeviceUser>();
                    if (includeUsers)
                    {
                        var seenUsers = new HashSet<int>();
                        bool readUsersOk = _use64BitDll ? Native64.ReadAllUserID(machineNo) : Native32.ReadAllUserID(machineNo);
                        if (readUsersOk)
                        {
                            int ue = 0;
                            while (_use64BitDll
                                ? Native64.GetAllUserID(machineNo, out ue, out _, out _, out _, out _)
                                : Native32.GetAllUserID(machineNo, out ue, out _, out _, out _, out _))
                            {
                                if (!seenUsers.Add(ue)) continue;
                                string uname = "";
                                if (_use64BitDll) Native64.GetUserName1(machineNo, ue, out uname);
                                else Native32.GetUserName1(machineNo, ue, out uname);
                                uname = string.IsNullOrEmpty(uname) ? "" : uname.Trim('\0').Trim();
                                var uid = ue.ToString();
                                users.Add(new RealtimeDeviceUser
                                {
                                    UserId = uid,
                                    CardNo = uid.Length < 8 ? uid.PadLeft(8, '0') : uid,
                                    Name = uname
                                });
                            }
                        }
                    }

                    int totalCount = 0;
                    var allLogs = new List<RealtimeDeviceLog>(4096);
                    bool readLogsOk = _use64BitDll ? Native64.ReadAllGLogData(machineNo) : Native32.ReadAllGLogData(machineNo);
                    if (readLogsOk)
                    {
                        int en = 0, vm = 0, ly = 0, lm = 0, ld = 0, lh = 0, lmin = 0, ls = 0;
                        while (_use64BitDll
                            ? Native64.GetAllGLogData(machineNo, out _, out en, out _, out vm, out ly, out lm, out ld, out lh, out lmin, out ls)
                            : Native32.GetAllGLogData(machineNo, out _, out en, out _, out vm, out ly, out lm, out ld, out lh, out lmin, out ls))
                        {
                            totalCount++;
                            allLogs.Add(new RealtimeDeviceLog
                            {
                                UserId = en.ToString(),
                                PunchTime = $"{ly:D4}-{lm:D2}-{ld:D2} {lh:D2}:{lmin:D2}:{ls:D2}",
                                Inout = ((vm & 1) == 1 && vm < 10) ? "OUT" : "IN"
                            });
                            if (allLogs.Count >= 100000)
                            {
                                break;
                            }
                        }
                    }

                    // Sort chronologically before keeping the newest window so ring-wrap device ordering never drops recent punches
                    allLogs.Sort((a, b) => string.Compare(a.PunchTime, b.PunchTime, StringComparison.Ordinal));
                    var ring = allLogs.Count > maxLogs
                        ? allLogs.GetRange(allLogs.Count - maxLogs, maxLogs)
                        : allLogs;

                    return new RealtimePullResult
                    {
                        Ok = true,
                        DeviceSerial = devSn,
                        DeviceTime = devTime,
                        TotalOnDevice = totalCount,
                        Users = users,
                        Logs = ring
                    };
                }
                finally
                {
                    if (_use64BitDll) Native64.Disconnect(machineNo);
                    else Native32.Disconnect(machineNo);
                }
            }
            catch (Exception ex)
            {
                return new RealtimePullResult
                {
                    Ok = false,
                    Error = $"Realtime SDK error ({cleanIp}:{port}): {ex.Message}"
                };
            }
        }
    }
}
