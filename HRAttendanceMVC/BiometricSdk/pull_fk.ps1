param(
    [string]$Ip = "192.168.29.158",
    [int]$Port = 5005,
    [int]$MachineNo = 1,
    [string]$SerialNo = "",
    [int]$MaxLogs = 5000,
    [switch]$SkipUsers
)

$ErrorActionPreference = "Stop"

# Normalize IP octets (e.g. 192.168.029.158 -> 192.168.29.158) so Winsock never rejects leading zeros
$cleanIp = ($Ip.Trim() -split '\.' | ForEach-Object { if ($_ -match '^\d+$') { [int]$_ } else { $_ } }) -join '.'

$localSdk = Join-Path $PSScriptRoot "sdk"
$appSdk = "C:\Program Files (x86)\Attendance Management System\AttendanceTracker11.9"
$sdkDir = if (Test-Path (Join-Path $localSdk "SBXPCDLL.dll")) { $localSdk } elseif (Test-Path (Join-Path $appSdk "SBXPCDLL.dll")) { $appSdk } else { "" }

if (-not $sdkDir) {
    Write-Output (@{ ok = $false; error = "Realtime SDK DLLs not found in sdk/" } | ConvertTo-Json -Compress)
    exit 0
}

$env:PATH = "$sdkDir;$env:PATH"
$is64 = ([IntPtr]::Size -eq 8)

$dllName = if ($is64 -and (Test-Path (Join-Path $sdkDir "SBXPCDLL64.dll"))) { "SBXPCDLL64.dll" } else { "SBXPCDLL.dll" }

Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

public class SBX {
    [DllImport("$dllName", EntryPoint="_DotNET", CallingConvention=CallingConvention.StdCall)]
    public static extern void DotNET();
    [DllImport("$dllName", EntryPoint="_ConnectTcpip", CallingConvention=CallingConvention.StdCall)]
    public static extern bool ConnectTcpip(int dwMachineNumber, [MarshalAs(UnmanagedType.BStr)] ref string lpszIPAddress, int dwPortNumber, int dwPassWord);
    [DllImport("$dllName", EntryPoint="_Disconnect", CallingConvention=CallingConvention.StdCall)]
    public static extern void Disconnect(int dwMachineNumber);
    [DllImport("$dllName", EntryPoint="_GetSerialNumber", CallingConvention=CallingConvention.StdCall)]
    public static extern bool GetSerialNumber(int dwMachineNumber, [MarshalAs(UnmanagedType.BStr)] out string lpszSerialNumber);
    [DllImport("$dllName", EntryPoint="_GetDeviceTime", CallingConvention=CallingConvention.StdCall)]
    public static extern bool GetDeviceTime(int dwMachineNumber, out int y, out int m, out int d, out int h, out int min, out int s, out int dow);
    [DllImport("$dllName", EntryPoint="_ReadAllUserID", CallingConvention=CallingConvention.StdCall)]
    public static extern bool ReadAllUserID(int dwMachineNumber);
    [DllImport("$dllName", EntryPoint="_GetAllUserID", CallingConvention=CallingConvention.StdCall)]
    public static extern bool GetAllUserID(int dwMachineNumber, out int enroll, out int eMach, out int backup, out int priv, out int enabled);
    [DllImport("$dllName", EntryPoint="_GetUserName1", CallingConvention=CallingConvention.StdCall)]
    public static extern bool GetUserName1(int dwMachineNumber, int enroll, [MarshalAs(UnmanagedType.BStr)] out string name);
    [DllImport("$dllName", EntryPoint="_ReadAllGLogData", CallingConvention=CallingConvention.StdCall)]
    public static extern bool ReadAllGLogData(int dwMachineNumber);
    [DllImport("$dllName", EntryPoint="_GetAllGLogData", CallingConvention=CallingConvention.StdCall)]
    public static extern bool GetAllGLogData(int dwMachineNumber, out int tMach, out int enroll, out int eMach, out int vmode, out int y, out int m, out int d, out int h, out int min, out int s);

    public sealed class LogEntry {
        public string userId;
        public string punchTime;
        public string inout;
        public string serialNo;
    }

    public sealed class UserEntry {
        public string userId;
        public string name;
    }

    public static List<UserEntry> ReadUsersFast(int machineNo) {
        var list = new List<UserEntry>();
        var seen = new HashSet<int>();
        if (!ReadAllUserID(machineNo)) return list;
        int ue, uem, ub, up, uen;
        while (GetAllUserID(machineNo, out ue, out uem, out ub, out up, out uen)) {
            if (seen.Add(ue)) {
                string uname = "";
                GetUserName1(machineNo, ue, out uname);
                uname = string.IsNullOrEmpty(uname) ? "" : uname.Trim('\0').Trim();
                list.Add(new UserEntry { userId = ue.ToString(), name = uname });
            }
        }
        return list;
    }

    public static List<LogEntry> ReadRecentLogsFast(int machineNo, string snOut, int maxLogs, out int totalCount) {
        totalCount = 0;
        if (!ReadAllGLogData(machineNo)) return new List<LogEntry>();

        var allEntries = new List<LogEntry>();
        int tm, en, em, vm, ly, lm, ld, lh, lmin, ls;
        while (GetAllGLogData(machineNo, out tm, out en, out em, out vm, out ly, out lm, out ld, out lh, out lmin, out ls)) {
            totalCount++;
            allEntries.Add(new LogEntry {
                userId = en.ToString(),
                punchTime = string.Format("{0:D4}-{1:D2}-{2:D2} {3:D2}:{4:D2}:{5:D2}", ly, lm, ld, lh, lmin, ls),
                inout = ((vm & 1) == 1 && vm < 10) ? "OUT" : "IN",
                serialNo = snOut
            });
            if (allEntries.Count >= 100000) break;
        }
        allEntries.Sort((a, b) => string.Compare(a.punchTime, b.punchTime, StringComparison.Ordinal));
        if (allEntries.Count > maxLogs) {
            return allEntries.GetRange(allEntries.Count - maxLogs, maxLogs);
        }
        return allEntries;
    }
}
"@

[SBX]::DotNET()
$ipRef = $cleanIp
$connected = [SBX]::ConnectTcpip($MachineNo, [ref]$ipRef, $Port, 0)

if ($connected) {
    try {
        $deviceSn = ""
        [void][SBX]::GetSerialNumber($MachineNo, [ref]$deviceSn)
        $deviceSn = if ($deviceSn) { $deviceSn.Trim() } else { "" }

        $y=0;$m=0;$d=0;$h=0;$min=0;$s=0;$dow=0
        $rt = [SBX]::GetDeviceTime($MachineNo, [ref]$y, [ref]$m, [ref]$d, [ref]$h, [ref]$min, [ref]$s, [ref]$dow)
        $deviceTime = if ($rt) { "{0:D4}-{1:D2}-{2:D2} {3:D2}:{4:D2}:{5:D2}" -f $y,$m,$d,$h,$min,$s } else { "" }

        $users = if ($SkipUsers) { @() } else { [SBX]::ReadUsersFast($MachineNo) }
        $snOut = if ($SerialNo) { $SerialNo } else { $deviceSn }
        $total = 0
        $recentLogs = [SBX]::ReadRecentLogsFast($MachineNo, $snOut, $MaxLogs, [ref]$total)

        Write-Output (@{
            ok = $true
            deviceSerial = $deviceSn
            deviceTime = $deviceTime
            totalOnDevice = $total
            users = $users
            logs = $recentLogs
        } | ConvertTo-Json -Depth 4 -Compress)
    } finally {
        [SBX]::Disconnect($MachineNo)
    }
    exit 0
}

# Fallback to FKAttend.dll (32-bit only) for older PEFIS devices
if (-not $is64 -and (Test-Path (Join-Path $sdkDir "FKAttend.dll"))) {
    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
using System.Text;

public class FKPull {
    [DllImport("FKAttend.dll", CallingConvention = CallingConvention.StdCall, CharSet = CharSet.Ansi)]
    public static extern int FK_ConnectNet(int nMachineNo, string pstrIpAddress, int nNetPort, int nTimeOut, int nProtocolType, int nNetPassword, int nLicense);
    [DllImport("FKAttend.dll", CallingConvention = CallingConvention.StdCall)]
    public static extern void FK_DisConnect(int nHandleIndex);
    [DllImport("FKAttend.dll", CallingConvention = CallingConvention.StdCall, CharSet = CharSet.Ansi)]
    public static extern int FK_GetProductData(int nHandleIndex, int nDataIndex, StringBuilder pstrValue);
    [DllImport("FKAttend.dll", CallingConvention = CallingConvention.StdCall)]
    public static extern int FK_GetDeviceTime_1(int nHandleIndex, out int y, out int m, out int d, out int hh, out int mm, out int ss, out int dow);
    [DllImport("FKAttend.dll", CallingConvention = CallingConvention.StdCall)]
    public static extern int FK_LoadGeneralLogData(int nHandleIndex, int nReadMark);
    [DllImport("FKAttend.dll", CallingConvention = CallingConvention.StdCall)]
    public static extern int FK_GetGeneralLogData_1(int nHandleIndex, out int enroll, out int vmode, out int iomode, out int y, out int m, out int d, out int hh, out int mm, out int ss);
}
"@
    $fh = [FKPull]::FK_ConnectNet($MachineNo, $cleanIp, $Port, 2500, 0, 0, 1261)
    if ($fh -le 0) { $fh = [FKPull]::FK_ConnectNet($MachineNo, $cleanIp, $Port, 2500, 0, 0, 0) }
    if ($fh -gt 0) {
        try {
            $sb = New-Object System.Text.StringBuilder 128
            $rp = [FKPull]::FK_GetProductData($fh, 1, $sb)
            $deviceSn = if ($rp -eq 1) { $sb.ToString().Trim() } else { "" }
            $y=0;$m=0;$d=0;$hh=0;$mm=0;$ss=0;$dow=0
            $rt = [FKPull]::FK_GetDeviceTime_1($fh, [ref]$y, [ref]$m, [ref]$d, [ref]$hh, [ref]$mm, [ref]$ss, [ref]$dow)
            $deviceTime = if ($rt -eq 1) { "{0:D4}-{1:D2}-{2:D2} {3:D2}:{4:D2}:{5:D2}" -f $y,$m,$d,$hh,$mm,$ss } else { "" }
            $logsAll = New-Object System.Collections.ArrayList
            if ([FKPull]::FK_LoadGeneralLogData($fh, 0) -eq 1) {
                $en=0;$vm=0;$io=0;$ly=0;$lm=0;$lday=0;$lh=0;$lmin=0;$ls=0
                $snOut = if ($SerialNo) { $SerialNo } else { $deviceSn }
                while ([FKPull]::FK_GetGeneralLogData_1($fh, [ref]$en, [ref]$vm, [ref]$io, [ref]$ly, [ref]$lm, [ref]$lday, [ref]$lh, [ref]$lmin, [ref]$ls) -eq 1) {
                    [void]$logsAll.Add(@{
                        userId = "$en"
                        punchTime = ("{0:D4}-{1:D2}-{2:D2} {3:D2}:{4:D2}:{5:D2}" -f $ly,$lm,$lday,$lh,$lmin,$ls)
                        inout = if ($io -eq 1) { "OUT" } else { "IN" }
                        serialNo = $snOut
                    })
                }
            }
            $total = $logsAll.Count
            $recentLogs = if ($total -gt $MaxLogs) { $logsAll.GetRange($total - $MaxLogs, $MaxLogs) } else { $logsAll }
            Write-Output (@{ ok = $true; deviceSerial = $deviceSn; deviceTime = $deviceTime; totalOnDevice = $total; users = @(); logs = $recentLogs } | ConvertTo-Json -Depth 4 -Compress)
        } finally {
            [FKPull]::FK_DisConnect($fh)
        }
        exit 0
    }
}

Write-Output (@{ ok = $false; error = "Machine $cleanIp`:$Port connect nahi ho payi (check power, Wi-Fi, IP, or port)" } | ConvertTo-Json -Compress)
