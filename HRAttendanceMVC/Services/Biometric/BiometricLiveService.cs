using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using HRAttendanceMVC.Application.Interfaces;
using HRAttendanceMVC.Domain.Enums;
using HRAttendanceMVC.Domain.Helpers;
using HRAttendanceMVC.Helpers;
using HRAttendanceMVC.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace HRAttendanceMVC.Services.Biometric;

public sealed class BiometricLiveService
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private readonly IWebHostEnvironment _env;
    private readonly ILogger<BiometricLiveService> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<int, SemaphoreSlim> _orgLocks = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _ipPullLocks = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentQueue<BiometricPacketLog> _packetLogs = new();
    private readonly ConcurrentDictionary<string, BiometricPendingDevice> _pendingDevices = new(StringComparer.OrdinalIgnoreCase);

    // MDB cache per org
    private sealed class MdbCacheEntry
    {
        public long MtimeTicks { get; set; } = -1;
        public long Size { get; set; } = -1;
        public DateTime LastAttemptUtc { get; set; } = DateTime.MinValue;
        public string? SyncedAt { get; set; }
        public bool Ok { get; set; }
        public string? Error { get; set; }
        public List<Dictionary<string, string>> Employees { get; set; } = new();
        public List<Dictionary<string, string>> Machines { get; set; } = new();
        public List<Dictionary<string, string>> MachineDetails { get; set; } = new();
        public List<Dictionary<string, string>> Punches { get; set; } = new();
    }

    private readonly ConcurrentDictionary<int, MdbCacheEntry> _mdbCache = new();
    private readonly SemaphoreSlim _mdbSyncLock = new(1, 1);

    public bool PushListenerActive { get; set; }
    public string? PushListenerError { get; set; }

    public BiometricLiveService(IWebHostEnvironment env, ILogger<BiometricLiveService> logger, TimeProvider? timeProvider = null)
    {
        _env = env;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
        Directory.CreateDirectory(GetBaseDataDir());
        Directory.CreateDirectory(GetCacheDir());
    }

    private SemaphoreSlim GetOrgLock(int orgId) => _orgLocks.GetOrAdd(orgId, _ => new SemaphoreSlim(1, 1));

    private string GetBaseDataDir() => Path.Combine(_env.ContentRootPath, "App_Data", "Biometric");
    private string GetCacheDir() => Path.Combine(GetBaseDataDir(), "cache");
    private string GetOrgDir(int orgId)
    {
        var dir = Path.Combine(GetBaseDataDir(), $"org_{orgId}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private string GetMachinesFile(int orgId) => Path.Combine(GetOrgDir(orgId), "machines.json");
    private string GetPunchesFile(int orgId) => Path.Combine(GetOrgDir(orgId), "punches.json");
    private string GetDeviceUsersFile(int orgId) => Path.Combine(GetOrgDir(orgId), "device_users.json");
    private string GetSettingsFile(int orgId) => Path.Combine(GetOrgDir(orgId), "settings.json");

    private string? ResolveScriptPath(string fileName)
    {
        var contentPath = Path.Combine(_env.ContentRootPath, "BiometricSdk", fileName);
        if (File.Exists(contentPath)) return contentPath;
        var basePath = Path.Combine(AppContext.BaseDirectory, "BiometricSdk", fileName);
        if (File.Exists(basePath)) return basePath;
        return null;
    }

    private string FormatNow() => TimeHelper.NowFrom(_timeProvider).ToString("yyyy-MM-dd HH:mm:ss");

    public static string NormalizeCard(string? val)
    {
        var s = (val ?? "").Trim();
        if (string.IsNullOrEmpty(s)) return "";
        if (Regex.IsMatch(s, @"^\d+$") && s.Length < 8) return s.PadLeft(8, '0');
        return s;
    }

    public static string NormalizeIpStr(string? ip)
    {
        var s = (ip ?? "").Trim();
        if (string.IsNullOrEmpty(s)) return "";
        var parts = s.Split('.');
        return string.Join(".", parts.Select(p => int.TryParse(p, out var n) && Regex.IsMatch(p, @"^\d+$") ? n.ToString() : p));
    }

    private static string MakeToken() => "bio_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();

    public static string MapVerifyInOut(string? code)
    {
        var s = (code ?? "").Trim().ToUpperInvariant();
        if (s is "1" or "OUT" or "CHECKOUT" or "CHECK-OUT") return "OUT";
        if (s is "0" or "IN" or "CHECKIN" or "CHECK-IN") return "IN";
        if (s is "2" or "BREAKOUT") return "BREAK-OUT";
        if (s is "3" or "BREAKIN") return "BREAK-IN";
        return string.IsNullOrEmpty(s) ? "IN" : s;
    }

    private static T ReadJson<T>(string path, T fallback)
    {
        try
        {
            if (!File.Exists(path)) return fallback;
            var raw = File.ReadAllText(path).TrimStart('\uFEFF');
            if (string.IsNullOrWhiteSpace(raw)) return fallback;
            return JsonSerializer.Deserialize<T>(raw, JsonOpts) ?? fallback;
        }
        catch
        {
            return fallback;
        }
    }

    private static void WriteJson<T>(string path, T data)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var json = JsonSerializer.Serialize(data, JsonOpts);
        File.WriteAllText(path, json);
    }

    private BiometricSettings GetSettings(int orgId)
    {
        var file = GetSettingsFile(orgId);
        if (!File.Exists(file))
        {
            var def = new BiometricSettings();
            WriteJson(file, def);
            return def;
        }
        return ReadJson(file, new BiometricSettings());
    }

    public void LogPacket(string source, string detail, string preview = "")
    {
        _packetLogs.Enqueue(new BiometricPacketLog
        {
            Time = FormatNow(),
            Source = source,
            Detail = detail,
            Preview = (preview ?? "").Length > 220 ? preview![..220] : (preview ?? "")
        });
        while (_packetLogs.Count > 50 && _packetLogs.TryDequeue(out _)) { }
    }

    public void RecordPendingDevice(string? serialNo, string? remoteIp, string? protocol)
    {
        var sn = (serialNo ?? "").Trim();
        if (string.IsNullOrEmpty(sn) || string.Equals(sn, "unknown", StringComparison.OrdinalIgnoreCase))
            return;

        _pendingDevices[sn] = new BiometricPendingDevice
        {
            SerialNo = sn,
            RemoteIp = remoteIp ?? "",
            Protocol = string.IsNullOrWhiteSpace(protocol) ? "Push" : protocol,
            LastSeen = FormatNow()
        };
    }

    private List<BiometricPendingDevice> GetPendingDevicesList(IEnumerable<BiometricMachineConfig> machines)
    {
        var registered = new HashSet<string>(
            machines.Select(m => (m.SerialNo ?? "").Trim().ToLowerInvariant()).Where(s => s.Length > 0));
        var outList = new List<BiometricPendingDevice>();
        foreach (var kv in _pendingDevices)
        {
            if (registered.Contains(kv.Key.ToLowerInvariant()))
                _pendingDevices.TryRemove(kv.Key, out _);
            else
                outList.Add(kv.Value);
        }
        return outList;
    }

    public static List<BiometricLocalIpInfo> GetLocalIPs()
    {
        var list = new List<BiometricLocalIpInfo>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork)
                    {
                        var addr = ua.Address.ToString();
                        if (!addr.StartsWith("127.") && !addr.StartsWith("169.254."))
                        {
                            list.Add(new BiometricLocalIpInfo { Interface = ni.Name, Address = addr });
                        }
                    }
                }
            }
        }
        catch { }
        return list;
    }

    private static async Task<bool> ProbePortAsync(string ip, int port, int timeoutMs = 650, CancellationToken ct = default)
    {
        try
        {
            using var client = new TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            await client.ConnectAsync(ip, port, cts.Token);
            return client.Connected;
        }
        catch
        {
            return false;
        }
    }

    public async Task<List<object>> ScanNetworkAsync(CancellationToken ct = default)
    {
        var ips = GetLocalIPs();
        var selfIps = new HashSet<string>(ips.Select(x => x.Address));
        var subnets = new HashSet<string>();
        foreach (var item in ips)
        {
            var parts = item.Address.Split('.');
            if (parts.Length == 4) subnets.Add($"{parts[0]}.{parts[1]}.{parts[2]}");
        }

        var targets = new List<(string Ip, int Port, string Brand, string Model)>();
        foreach (var sub in subnets)
        {
            for (int i = 1; i <= 254; i++)
            {
                var ip = $"{sub}.{i}";
                if (selfIps.Contains(ip)) continue;
                targets.Add((ip, 5005, "Realtime", "RS9W / FK"));
                targets.Add((ip, 4370, "eSSL / ZKTeco", "ADMS / ZK"));
            }
        }

        var found = new ConcurrentBag<object>();
        await Parallel.ForEachAsync(targets, new ParallelOptions { MaxDegreeOfParallelism = 60, CancellationToken = ct }, async (t, token) =>
        {
            if (await ProbePortAsync(t.Ip, t.Port, 650, token))
            {
                found.Add(new { ip = t.Ip, port = t.Port, brand = t.Brand, model = t.Model });
            }
        });
        return found.ToList();
    }

    private async Task<JsonElement?> RunPowerShellJsonAsync(string psExe, string scriptPath, string[] args, int timeoutMs)
    {
        if (!OperatingSystem.IsWindows()) return null;

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = psExe,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-ExecutionPolicy");
            psi.ArgumentList.Add("Bypass");
            psi.ArgumentList.Add("-File");
            psi.ArgumentList.Add(scriptPath);
            foreach (var a in args) psi.ArgumentList.Add(a);

            using var proc = Process.Start(psi);
            if (proc == null) return null;

            using var cts = new CancellationTokenSource(timeoutMs);
            var stdoutTask = proc.StandardOutput.ReadToEndAsync(cts.Token);
            var stderrTask = proc.StandardError.ReadToEndAsync(cts.Token);

            try
            {
                await proc.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                throw;
            }

            var stdout = (await stdoutTask).TrimStart('\uFEFF').Trim();
            var stderr = (await stderrTask).Trim();

            if (string.IsNullOrWhiteSpace(stdout))
            {
                if (!string.IsNullOrWhiteSpace(stderr))
                    _logger.LogWarning("PowerShell script {Script} error: {Stderr}", scriptPath, stderr);
                return null;
            }

            // Find JSON payload line if any warning preceded it
            var jsonLine = stdout;
            var braceIdx = stdout.IndexOf('{');
            if (braceIdx > 0) jsonLine = stdout[braceIdx..];

            using var doc = JsonDocument.Parse(jsonLine);
            return doc.RootElement.Clone();
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("PowerShell script {Script} timed out after {TimeoutMs}ms", scriptPath, timeoutMs);
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "PowerShell script {Script} failed", scriptPath);
            return null;
        }
    }

    private string GetPowerShell32Exe()
    {
        var sysWow = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "SysWOW64", "WindowsPowerShell", "v1.0", "powershell.exe");
        return File.Exists(sysWow) ? sysWow : "powershell.exe";
    }

    private async Task<MdbCacheEntry> SyncRealtimeMdbAsync(int orgId, bool force = false)
    {
        await _mdbSyncLock.WaitAsync();
        try
        {
            var entry = _mdbCache.GetOrAdd(orgId, _ => new MdbCacheEntry());
            var settings = GetSettings(orgId);

            if (!OperatingSystem.IsWindows())
            {
                entry.Ok = false;
                entry.Error = "Cloud mode (no local Windows Realtime App)";
                return entry;
            }

            if (string.IsNullOrWhiteSpace(settings.MdbPath) || !File.Exists(settings.MdbPath))
            {
                entry.Ok = false;
                entry.Error = $"Database file not found at {settings.MdbPath}";
                return entry;
            }

            var fi = new FileInfo(settings.MdbPath);
            var ageMs = (DateTime.UtcNow - entry.LastAttemptUtc).TotalMilliseconds;
            if (!force && entry.Ok && entry.MtimeTicks == fi.LastWriteTimeUtc.Ticks && entry.Size == fi.Length && ageMs < 5000)
            {
                return entry;
            }

            var readScript = ResolveScriptPath("read_mdb.ps1");
            if (readScript == null)
            {
                entry.Ok = false;
                entry.Error = "read_mdb.ps1 not found in BiometricSdk folder.";
                return entry;
            }

            var rootOpt = await RunPowerShellJsonAsync(
                GetPowerShell32Exe(),
                readScript,
                new[] { "-MdbPath", settings.MdbPath, "-CacheDir", GetCacheDir() },
                15000);

            if (rootOpt == null)
            {
                entry.Ok = false;
                entry.Error = "Failed to read Realtime database";
                return entry;
            }

            var root = rootOpt.Value;
            var ok = root.TryGetProperty("ok", out var okProp) && okProp.ValueKind == JsonValueKind.True;
            if (!ok)
            {
                entry.Ok = false;
                entry.Error = root.TryGetProperty("error", out var errProp) ? errProp.GetString() : "Failed to read Realtime database";
                return entry;
            }

            entry.MtimeTicks = fi.LastWriteTimeUtc.Ticks;
            entry.Size = fi.Length;
            entry.LastAttemptUtc = DateTime.UtcNow;
            entry.SyncedAt = root.TryGetProperty("syncedAt", out var sa) ? sa.GetString() : FormatNow();
            entry.Ok = true;
            entry.Error = null;
            entry.Employees = ExtractRowDicts(root, "employees");
            entry.Machines = ExtractRowDicts(root, "machines");
            entry.MachineDetails = ExtractRowDicts(root, "machineDetails");
            entry.Punches = ExtractRowDicts(root, "punches");
            return entry;
        }
        finally
        {
            _mdbSyncLock.Release();
        }
    }

    private static List<Dictionary<string, string>> ExtractRowDicts(JsonElement root, string propName)
    {
        var list = new List<Dictionary<string, string>>();
        if (!root.TryGetProperty(propName, out var el)) return list;

        IEnumerable<JsonElement> items = el.ValueKind == JsonValueKind.Array
            ? el.EnumerateArray().AsEnumerable()
            : (el.ValueKind == JsonValueKind.Object ? new[] { el } : Array.Empty<JsonElement>());

        foreach (var item in items)
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in item.EnumerateObject())
            {
                dict[p.Name] = p.Value.ValueKind == JsonValueKind.Null ? "" : p.Value.ToString();
            }
            list.Add(dict);
        }
        return list;
    }

    private void SaveDeviceUsersUnlocked(int orgId, List<BiometricDeviceUser> usersList)
    {
        if (usersList.Count == 0) return;
        var file = GetDeviceUsersFile(orgId);
        var existing = ReadJson(file, new List<BiometricDeviceUser>());
        var byId = existing.ToDictionary(u => u.UserId, u => u, StringComparer.OrdinalIgnoreCase);

        foreach (var u in usersList)
        {
            var uid = (u.UserId ?? "").Trim();
            if (string.IsNullOrEmpty(uid)) continue;
            byId.TryGetValue(uid, out var prev);
            var cleanName = !string.IsNullOrWhiteSpace(u.Name) ? u.Name.Trim() : (prev?.Name ?? $"User {uid}");
            byId[uid] = new BiometricDeviceUser
            {
                UserId = uid,
                CardNo = NormalizeCard(uid),
                Name = cleanName
            };
        }

        WriteJson(file, byId.Values.ToList());
    }

    public async Task<(int OrgId, BiometricMachineConfig? Machine)> FindMachineAcrossAllOrgsAsync(string? serialNo, string? token)
    {
        var baseDir = GetBaseDataDir();
        if (!Directory.Exists(baseDir)) return (0, null);

        foreach (var dir in Directory.GetDirectories(baseDir, "org_*"))
        {
            var folderName = Path.GetFileName(dir);
            if (!int.TryParse(folderName.AsSpan(4), out var orgId)) continue;

            var machines = ReadJson(GetMachinesFile(orgId), new List<BiometricMachineConfig>());
            var active = machines.Where(m => m.Enabled).ToList();

            if (!string.IsNullOrWhiteSpace(token))
            {
                var byTok = active.FirstOrDefault(m => !string.IsNullOrEmpty(m.Token) && string.Equals(m.Token, token, StringComparison.Ordinal));
                if (byTok != null) return (orgId, byTok);
            }

            var sn = (serialNo ?? "").Trim().ToLowerInvariant();
            if (!string.IsNullOrEmpty(sn) && sn != "unknown" && sn != "remote")
            {
                var bySn = active.FirstOrDefault(m => (m.SerialNo ?? "").Trim().ToLowerInvariant() == sn);
                if (bySn != null) return (orgId, bySn);
            }
        }

        return (0, null);
    }

    public async Task<bool> MarkAdmsHeartbeatAsync(int orgId, string serialNo)
    {
        var sem = GetOrgLock(orgId);
        await sem.WaitAsync();
        try
        {
            var machines = ReadJson(GetMachinesFile(orgId), new List<BiometricMachineConfig>());
            var sn = (serialNo ?? "").Trim().ToLowerInvariant();
            var tm = machines.FirstOrDefault(m => m.Enabled && (m.SerialNo ?? "").Trim().ToLowerInvariant() == sn);
            if (tm == null) return false;
            tm.LastStatus = "Connected (ADMS Live)";
            tm.LastSeen = FormatNow();
            WriteJson(GetMachinesFile(orgId), machines);
            return true;
        }
        finally
        {
            sem.Release();
        }
    }

    private async Task<(int Added, int Blocked)> SaveCustomPunchesInternalAsync(
        int orgId,
        List<BiometricIncomingPunch> incomingList,
        string? defaultSn,
        string? defaultToken,
        string? remoteIp,
        IServiceProvider? serviceProvider,
        bool callerHoldsOrgLock = false)
    {
        if (incomingList.Count == 0) return (0, 0);

        var sem = GetOrgLock(orgId);
        if (!callerHoldsOrgLock) await sem.WaitAsync();

        List<BiometricStoredPunch> newlyAdded;
        try
        {
            var punchesFile = GetPunchesFile(orgId);
            var machinesFile = GetMachinesFile(orgId);
            var existing = ReadJson(punchesFile, new List<BiometricStoredPunch>());
            var machines = ReadJson(machinesFile, new List<BiometricMachineConfig>());
            var activeMachines = machines.Where(m => m.Enabled).ToList();

            var seenKeys = new HashSet<string>(
                existing.Select(p => $"{(p.SerialNo ?? "").ToLowerInvariant()}|{(string.IsNullOrEmpty(p.CardNo) ? p.RawUserId : p.CardNo)}|{p.PunchTime}"));

            int added = 0;
            int blocked = 0;
            newlyAdded = new List<BiometricStoredPunch>();

            foreach (var item in incomingList)
            {
                var cardNo = NormalizeCard(!string.IsNullOrWhiteSpace(item.CardNo) ? item.CardNo : item.UserId);
                var rawUserId = (item.UserId ?? item.CardNo ?? "").Trim();
                var punchTime = NormalizePunchTime(item.PunchTime);
                var reqToken = !string.IsNullOrWhiteSpace(item.Token) ? item.Token : (defaultToken ?? "");
                var reqSn = (!string.IsNullOrWhiteSpace(item.SerialNo) ? item.SerialNo : (defaultSn ?? "")).Trim();

                if (string.IsNullOrEmpty(rawUserId) && string.IsNullOrEmpty(cardNo)) continue;

                BiometricMachineConfig? authMachine = null;
                if (!string.IsNullOrWhiteSpace(reqToken))
                    authMachine = activeMachines.FirstOrDefault(m => m.Token == reqToken);
                if (authMachine == null && !string.IsNullOrWhiteSpace(reqSn) && reqSn.ToLowerInvariant() is not ("unknown" or "remote"))
                    authMachine = activeMachines.FirstOrDefault(m => (m.SerialNo ?? "").Trim().Equals(reqSn, StringComparison.OrdinalIgnoreCase));

                if (authMachine == null)
                {
                    blocked++;
                    RecordPendingDevice(reqSn, !string.IsNullOrWhiteSpace(item.RemoteIp) ? item.RemoteIp : remoteIp, item.Source);
                    LogPacket("Blocked Unregistered Machine", $"SN=\"{(string.IsNullOrEmpty(reqSn) ? "none" : reqSn)}\" rejected — register in Machine Setup");
                    continue;
                }

                var effectiveSn = !string.IsNullOrWhiteSpace(authMachine.SerialNo) ? authMachine.SerialNo : reqSn;
                var inout = MapVerifyInOut(item.Inout);
                var dedupeKey = $"{effectiveSn.ToLowerInvariant()}|{(string.IsNullOrEmpty(cardNo) ? rawUserId : cardNo)}|{punchTime}";

                if (seenKeys.Add(dedupeKey))
                {
                    var stored = new BiometricStoredPunch
                    {
                        Id = "cp-" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + "-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(3)).ToLowerInvariant(),
                        MachineId = authMachine.Id,
                        CardNo = string.IsNullOrEmpty(cardNo) ? rawUserId : cardNo,
                        RawUserId = string.IsNullOrEmpty(rawUserId) ? cardNo : rawUserId,
                        UserName = (item.UserName ?? "").Trim(),
                        PunchTime = punchTime,
                        Inout = inout,
                        SerialNo = effectiveSn,
                        MachineName = authMachine.Name,
                        Location = authMachine.Location,
                        Source = string.IsNullOrWhiteSpace(item.Source) ? "Direct Machine" : item.Source,
                        SyncedToAttendance = false
                    };
                    existing.Insert(0, stored);
                    newlyAdded.Add(stored);
                    added++;
                }

                var target = machines.FirstOrDefault(x => x.Id == authMachine.Id);
                if (target != null)
                {
                    target.LastSeen = punchTime;
                    target.LastStatus = "Online (Connected)";
                }
            }

            if (existing.Count > 15000)
            {
                existing.Sort((a, b) => string.Compare(b.PunchTime, a.PunchTime, StringComparison.Ordinal));
                existing.RemoveRange(15000, existing.Count - 15000);
            }

            if (added > 0)
            {
                WriteJson(punchesFile, existing);
                WriteJson(machinesFile, machines);
            }

            // Sync punches into HR Attendances SQL table (auto Punch-In + end-of-day / greater-time Punch-Out)
            if (serviceProvider != null && (added > 0 || existing.Any(p => !p.SyncedToAttendance)))
            {
                var syncedCount = await SyncPunchesToAttendanceDbAsync(orgId, existing, serviceProvider);
                if (syncedCount > 0)
                {
                    WriteJson(punchesFile, existing);
                }
            }

            return (added, blocked);
        }
        finally
        {
            if (!callerHoldsOrgLock) sem.Release();
        }
    }

    public Task<(int Added, int Blocked)> SaveIncomingPunchesAsync(
        int orgId,
        List<BiometricIncomingPunch> incomingList,
        string? defaultSn,
        string? defaultToken,
        string? remoteIp,
        IServiceProvider serviceProvider)
        => SaveCustomPunchesInternalAsync(orgId, incomingList, defaultSn, defaultToken, remoteIp, serviceProvider, callerHoldsOrgLock: false);

    private static readonly TimeSpan AutoCheckOutCutoffIst = new(23, 0, 0);

    public async Task SyncOrgPendingToAttendanceDbAsync(int orgId, IServiceProvider serviceProvider)
    {
        if (orgId <= 0 || serviceProvider == null) return;

        var sem = GetOrgLock(orgId);
        await sem.WaitAsync();
        try
        {
            var punchesFile = GetPunchesFile(orgId);
            var punches = ReadJson(punchesFile, new List<BiometricStoredPunch>());
            if (punches.Count > 0)
            {
                var syncedCount = await SyncPunchesToAttendanceDbAsync(orgId, punches, serviceProvider);
                if (syncedCount > 0) WriteJson(punchesFile, punches);
            }
        }
        finally
        {
            sem.Release();
        }
    }

    private async Task<int> SyncPunchesToAttendanceDbAsync(
        int orgId,
        List<BiometricStoredPunch> punches,
        IServiceProvider serviceProvider,
        int forceRecentDays = 0)
    {
        if (punches.Count == 0) return 0;

        var now = TimeHelper.NowFrom(_timeProvider);
        var todayStr = now.ToString("yyyy-MM-dd");
        var cutoffStr = forceRecentDays > 0
            ? now.Date.AddDays(-forceRecentDays).ToString("yyyy-MM-dd")
            : todayStr;

        var candidates = punches
            .Where(p => !p.SyncedToAttendance
                || p.PunchTime.StartsWith(todayStr, StringComparison.Ordinal)
                || (forceRecentDays > 0 && string.Compare(p.PunchTime, cutoffStr, StringComparison.Ordinal) >= 0))
            .ToList();

        if (candidates.Count == 0) return 0;

        var deviceUsers = ReadJson(GetDeviceUsersFile(orgId), new List<BiometricDeviceUser>());
        var inputs = candidates
            .Select(p => (p.CardNo, p.RawUserId, p.PunchTime, p.MachineName, p.SerialNo, Ref: (BiometricStoredPunch?)p, UserName: (string?)p.UserName))
            .ToList();

        return await ReconcileBiometricAttendanceAsync(orgId, inputs, deviceUsers, serviceProvider);
    }

    private async Task SyncMdbPunchesToAttendanceDbAsync(
        int orgId,
        List<BiometricPunchView> mdbPunches,
        IServiceProvider serviceProvider,
        List<Dictionary<string, string>>? mdbEmployees = null)
    {
        if (mdbPunches.Count == 0) return;

        var cutoff = TimeHelper.NowFrom(_timeProvider).Date.AddDays(-7);
        var deviceUsers = ReadJson(GetDeviceUsersFile(orgId), new List<BiometricDeviceUser>());
        var inputs = new List<(string CardNo, string RawUserId, string PunchTime, string MachineName, string SerialNo, BiometricStoredPunch? Ref, string? UserName)>();

        foreach (var p in mdbPunches)
        {
            if (DateTime.TryParse(p.PunchTime, out var dt) && dt.Date >= cutoff)
            {
                var pName = !IsPlaceholderDeviceName(p.EmpName) ? p.EmpName : null;
                inputs.Add((p.CardNo, p.ShortId, p.PunchTime, p.MachineName, p.SerialNo, null, pName));
            }
        }

        if (inputs.Count > 0)
        {
            await ReconcileBiometricAttendanceAsync(orgId, inputs, deviceUsers, serviceProvider, mdbEmployees);
        }
    }

    private async Task<int> ReconcileBiometricAttendanceAsync(
        int orgId,
        List<(string CardNo, string RawUserId, string PunchTime, string MachineName, string SerialNo, BiometricStoredPunch? Ref, string? UserName)> punches,
        List<BiometricDeviceUser> deviceUsers,
        IServiceProvider serviceProvider,
        List<Dictionary<string, string>>? mdbEmployees = null)
    {
        if (punches.Count == 0) return 0;

        try
        {
            using var scope = serviceProvider.CreateScope();
            var db = scope.ServiceProvider.GetService<AppDbContext>();
            if (db == null) return 0;

            var orgModes = await OrganizationAttendancePolicyHelper.GetModesForOrgAsync(db, orgId);
            if (!orgModes.AllowBiometric)
            {
                return 0;
            }

            var allowedHrIds = await GetOrgHrIdsAsync(db, orgId);
            var employees = await db.Employees.AsNoTracking()
                .Where(e => e.IsActive && allowedHrIds.Contains(e.HrUserId))
                .ToListAsync();

            if (employees.Count == 0) return 0;

            var shiftEndTime = AutoCheckOutCutoffIst;

            var now = TimeHelper.NowFrom(_timeProvider);
            if (mdbEmployees == null && _mdbCache.TryGetValue(orgId, out var cachedMdb) && cachedMdb.Ok)
            {
                mdbEmployees = cachedMdb.Employees;
            }
            var deviceUserNameByKey = BuildDeviceUserNameLookup(deviceUsers, mdbEmployees);

            var parsedItems = new List<(HRAttendanceMVC.Domain.Enities.Employee Emp, DateTime PunchDt, string DeviceLabel, BiometricStoredPunch? Ref)>();
            var rejectedSerialMismatches = new List<(List<string> Candidates, DateTime PunchDt, string DeviceName)>();
            foreach (var p in punches)
            {
                if (!DateTime.TryParseExact(p.PunchTime, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var punchDt)
                    && !DateTime.TryParse(p.PunchTime, out punchDt))
                {
                    continue;
                }

                var devName = ResolveDeviceUserName(p.CardNo, p.RawUserId, deviceUserNameByKey, p.UserName);
                if (!string.IsNullOrEmpty(devName))
                {
                    var cands = BuildPunchCandidates(p.CardNo, p.RawUserId);
                    if (cands.Count > 0)
                    {
                        rejectedSerialMismatches.Add((cands, punchDt, devName));
                    }
                }

                var emp = MatchEmployee(employees, p.CardNo, p.RawUserId, deviceUserNameByKey, p.UserName);
                if (emp == null)
                {
                    continue;
                }

                var deviceLabel = !string.IsNullOrWhiteSpace(p.MachineName)
                    ? $"{p.MachineName} ({p.SerialNo})"
                    : $"Biometric-{p.SerialNo}";

                parsedItems.Add((emp, punchDt, deviceLabel, p.Ref));
            }

            bool dbChanged = false;

            // Remove any stale auto-synced biometric row previously misattributed solely by serial/code
            // when the device user's name conflicts with that employee and no valid punch exists for them on that date.
            if (rejectedSerialMismatches.Count > 0)
            {
                var matchedEmpDates = parsedItems
                    .Select(x => (x.Emp.Id, x.PunchDt.Date))
                    .ToHashSet();

                foreach (var mismatch in rejectedSerialMismatches)
                {
                    var conflictingEmployees = employees.Where(e =>
                        !matchedEmpDates.Contains((e.Id, mismatch.PunchDt.Date)) &&
                        !IsEmployeeNameCompatible(e, mismatch.DeviceName) &&
                        MatchesSerialOrCodeCandidate(e, mismatch.Candidates)).ToList();

                    foreach (var badEmp in conflictingEmployees)
                    {
                        var staleRow = await db.Attendances.FirstOrDefaultAsync(a =>
                            a.EmployeeId == badEmp.Id &&
                            a.AttendanceDate == mismatch.PunchDt.Date &&
                            a.PunchSource == DomainStatusNames.SourceBiometric &&
                            a.CheckInSource == DomainStatusNames.SourceBiometric &&
                            a.Remarks == "Realtime Biometric Punch" &&
                            !a.IsEditedByEmployee &&
                            a.CheckIn.HasValue &&
                            a.CheckIn.Value == mismatch.PunchDt.TimeOfDay &&
                            (a.DeviceId == null || !a.DeviceId.Contains("Realtime-WiFi")));

                        if (staleRow != null)
                        {
                            db.Attendances.Remove(staleRow);
                            dbChanged = true;
                        }
                    }
                }
            }

            if (parsedItems.Count == 0)
            {
                if (dbChanged) await db.SaveChangesAsync();
                return 0;
            }

            int updatedRefs = 0;

            foreach (var grp in parsedItems.GroupBy(x => (x.Emp.Id, x.PunchDt.Date)))
            {
                var emp = grp.First().Emp;
                var targetDate = grp.Key.Date;
                var ordered = grp.OrderBy(x => x.PunchDt).ToList();
                var firstBioTime = ordered[0].PunchDt.TimeOfDay;
                var lastBioTime = ordered[^1].PunchDt.TimeOfDay;
                var deviceLabel = ordered[^1].DeviceLabel;
                bool isEndOfDay = targetDate < now.Date || (targetDate == now.Date && now.TimeOfDay >= shiftEndTime);

                var existing = await db.Attendances
                    .FirstOrDefaultAsync(a => a.EmployeeId == emp.Id && a.AttendanceDate == targetDate);

                if (existing == null)
                {
                    var att = new HRAttendanceMVC.Domain.Enities.Attendance
                    {
                        EmployeeId = emp.Id,
                        AttendanceDate = targetDate,
                        Status = DomainStatusNames.AttendancePresent,
                        CheckIn = firstBioTime,
                        CheckInSource = DomainStatusNames.SourceBiometric,
                        PunchSource = DomainStatusNames.SourceBiometric,
                        DeviceId = deviceLabel,
                        Remarks = "Realtime Biometric Punch"
                    };

                    if (isEndOfDay && lastBioTime > firstBioTime)
                    {
                        att.CheckOut = lastBioTime;
                        att.CheckOutSource = DomainStatusNames.SourceBiometric;
                    }

                    db.Attendances.Add(att);
                    dbChanged = true;
                }
                else
                {
                    bool rowDirty = false;

                    if (!existing.CheckIn.HasValue)
                    {
                        existing.CheckIn = firstBioTime;
                        existing.CheckInSource = DomainStatusNames.SourceBiometric;
                        existing.Status = DomainStatusNames.AttendancePresent;
                        existing.DeviceId = deviceLabel;
                        if (string.IsNullOrEmpty(existing.PunchSource) || existing.PunchSource == "System Auto")
                            existing.PunchSource = DomainStatusNames.SourceBiometric;
                        if (!string.IsNullOrWhiteSpace(existing.Remarks)
                            && existing.Remarks.StartsWith("Auto-marked Absent", StringComparison.OrdinalIgnoreCase))
                        {
                            existing.Remarks = "Biometric Punch";
                        }
                        rowDirty = true;
                    }
                    else if (firstBioTime < existing.CheckIn.Value)
                    {
                        existing.CheckIn = firstBioTime;
                        existing.CheckInSource = DomainStatusNames.SourceBiometric;
                        existing.DeviceId = deviceLabel;
                        if (existing.CheckOut.HasValue && existing.CheckOutSource == DomainStatusNames.SourceWebPortal)
                            existing.PunchSource = DomainStatusNames.SourceHybrid;
                        else if (string.IsNullOrEmpty(existing.PunchSource) || existing.PunchSource == DomainStatusNames.SourceWebPortal)
                            existing.PunchSource = DomainStatusNames.SourceBiometric;
                        rowDirty = true;
                    }

                    if (!isEndOfDay)
                    {
                        // Keep Live Work Timer running during the workday unless employee explicitly punched out via app.
                        if (existing.CheckOut.HasValue && existing.CheckOutSource == DomainStatusNames.SourceBiometric)
                        {
                            existing.CheckOut = null;
                            existing.CheckOutSource = null;
                            existing.PunchSource = existing.CheckInSource == DomainStatusNames.SourceWebPortal
                                ? DomainStatusNames.SourceWebPortal
                                : DomainStatusNames.SourceBiometric;
                            rowDirty = true;
                        }
                        else if (existing.CheckOut.HasValue && lastBioTime > existing.CheckOut.Value)
                        {
                            // App punch out already occurred; compare and take greater biometric punch time.
                            existing.CheckOut = lastBioTime;
                            existing.CheckOutSource = DomainStatusNames.SourceBiometric;
                            existing.DeviceId = deviceLabel;
                            existing.PunchSource = DomainStatusNames.SourceHybrid;
                            rowDirty = true;
                        }
                    }
                    else
                    {
                        // End of day reached: auto-fill CheckOut from last biometric punch, or keep MAX(AppCheckOut, LastBioTime).
                        if (!existing.CheckOut.HasValue)
                        {
                            if (existing.CheckIn.HasValue && lastBioTime > existing.CheckIn.Value)
                            {
                                if (existing.IsOnBreak && existing.BreakStartTime.HasValue)
                                {
                                    existing.TotalBreakSeconds += (int)Math.Max(0, (lastBioTime - existing.BreakStartTime.Value).TotalSeconds);
                                    existing.IsOnBreak = false;
                                    existing.BreakStartTime = null;
                                }

                                existing.CheckOut = lastBioTime;
                                existing.CheckOutSource = DomainStatusNames.SourceBiometric;
                                existing.DeviceId = deviceLabel;
                                existing.PunchSource = existing.CheckInSource == DomainStatusNames.SourceWebPortal
                                    ? DomainStatusNames.SourceHybrid
                                    : DomainStatusNames.SourceBiometric;
                                rowDirty = true;
                            }
                        }
                        else if (lastBioTime > existing.CheckOut.Value)
                        {
                            existing.CheckOut = lastBioTime;
                            existing.CheckOutSource = DomainStatusNames.SourceBiometric;
                            existing.DeviceId = deviceLabel;
                            existing.PunchSource = (existing.CheckInSource == DomainStatusNames.SourceWebPortal || existing.PunchSource == DomainStatusNames.SourceHybrid)
                                ? DomainStatusNames.SourceHybrid
                                : DomainStatusNames.SourceBiometric;
                            rowDirty = true;
                        }
                    }

                    if (rowDirty)
                    {
                        db.Attendances.Update(existing);
                        dbChanged = true;
                    }
                }

                // Freeze past-day / end-of-day punches as synced; keep today's punches active until end-of-day.
                if (isEndOfDay)
                {
                    foreach (var item in ordered)
                    {
                        if (item.Ref != null && !item.Ref.SyncedToAttendance)
                        {
                            item.Ref.SyncedToAttendance = true;
                            updatedRefs++;
                        }
                    }
                }
            }

            if (dbChanged)
            {
                await db.SaveChangesAsync();
            }

            return updatedRefs;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error reconciling biometric punches to Attendance table for org {OrgId}", orgId);
            return 0;
        }
    }

    public async Task<List<HRAttendanceMVC.Domain.Enities.Attendance>> SyncAndGetUnmatchedHistoryAsync(
        int orgId,
        IServiceProvider serviceProvider,
        DateTime minDate,
        int selectedYear,
        int selectedMonth,
        DateTime? exactDate = null,
        bool includeUnmatchedRows = true)
    {
        var result = new List<HRAttendanceMVC.Domain.Enities.Attendance>();
        if (orgId <= 0 || serviceProvider == null) return result;

        List<BiometricMachineConfig> savedMachines;
        List<BiometricStoredPunch> storedPunches;
        List<BiometricDeviceUser> deviceUsers;
        var sem = GetOrgLock(orgId);
        await sem.WaitAsync();
        try
        {
            savedMachines = ReadJson(GetMachinesFile(orgId), new List<BiometricMachineConfig>());
            storedPunches = ReadJson(GetPunchesFile(orgId), new List<BiometricStoredPunch>());
            deviceUsers = ReadJson(GetDeviceUsersFile(orgId), new List<BiometricDeviceUser>());
        }
        finally
        {
            sem.Release();
        }

        var activeMachines = savedMachines.Where(m => m.Enabled).ToList();
        if (savedMachines.Count > 0 && activeMachines.Count == 0)
        {
            return result;
        }

        var activeMachineIds = new HashSet<string>(activeMachines.Select(m => m.Id), StringComparer.OrdinalIgnoreCase);
        var activeSerials = new HashSet<string>(
            activeMachines.Select(m => (m.SerialNo ?? "").Trim()).Where(s => !string.IsNullOrEmpty(s)),
            StringComparer.OrdinalIgnoreCase);

        bool IsMachineEnabled(string? machineId, string? serialNo)
        {
            if (savedMachines.Count == 0) return true;
            if (!string.IsNullOrWhiteSpace(machineId) && activeMachineIds.Contains(machineId.Trim())) return true;
            if (!string.IsNullOrWhiteSpace(serialNo) && activeSerials.Contains(serialNo.Trim())) return true;
            return false;
        }

        bool MatchesPeriod(DateTime dt)
        {
            if (dt.Date < minDate.Date) return false;
            if (exactDate.HasValue) return dt.Date == exactDate.Value.Date;
            if (selectedMonth == 0) return dt.Year == selectedYear;
            return dt.Year == selectedYear && dt.Month == selectedMonth;
        }

        var periodItems = new List<(string CardNo, string RawUserId, string PunchTimeStr, DateTime PunchDt, string Inout, string MachineName, string SerialNo, string DeviceLabel, BiometricStoredPunch? Ref, string? UserName)>();
        var seenMinuteKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var cp in storedPunches)
        {
            if (!IsMachineEnabled(cp.MachineId, cp.SerialNo)) continue;
            if (!DateTime.TryParseExact(cp.PunchTime, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var punchDt)
                && !DateTime.TryParse(cp.PunchTime, out punchDt))
            {
                continue;
            }
            if (!MatchesPeriod(punchDt)) continue;

            var cardNo = (cp.CardNo ?? "").Trim();
            var rawId = (cp.RawUserId ?? "").Trim();
            var shortId = (!string.IsNullOrWhiteSpace(rawId) ? rawId : cardNo).TrimStart('0');
            if (string.IsNullOrEmpty(shortId)) shortId = !string.IsNullOrWhiteSpace(rawId) ? rawId : cardNo;
            var minPrefix = cp.PunchTime.Length >= 16 ? cp.PunchTime[..16] : punchDt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            seenMinuteKeys.Add($"{shortId}|{minPrefix}");

            var deviceLabel = !string.IsNullOrWhiteSpace(cp.MachineName)
                ? $"{cp.MachineName} ({cp.SerialNo})"
                : $"Biometric-{cp.SerialNo}";

            periodItems.Add((cardNo, rawId, cp.PunchTime, punchDt, MapVerifyInOut(cp.Inout), cp.MachineName, cp.SerialNo, deviceLabel, cp, cp.UserName));
        }

        List<Dictionary<string, string>>? mdbEmployees = null;
        var settings = GetSettings(orgId);
        if (OperatingSystem.IsWindows() && File.Exists(settings.MdbPath))
        {
            var mdb = await SyncRealtimeMdbAsync(orgId, force: false);
            if (mdb.Ok)
            {
                mdbEmployees = mdb.Employees;
            }
            if (mdb.Ok && mdb.Punches.Count > 0)
            {
                var machineBySn = activeMachines
                    .Where(m => !string.IsNullOrWhiteSpace(m.SerialNo))
                    .GroupBy(m => m.SerialNo!.Trim(), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                foreach (var mp in mdb.Punches)
                {
                    mp.TryGetValue("DeviceIp_SRNo", out var sn);
                    sn = (sn ?? "").Trim();
                    if (savedMachines.Count > 0 && !machineBySn.ContainsKey(sn)) continue;

                    mp.TryGetValue("PunchDatetime", out var pTime);
                    if (string.IsNullOrWhiteSpace(pTime) || !DateTime.TryParse(pTime, out var punchDt)) continue;
                    if (!MatchesPeriod(punchDt)) continue;

                    mp.TryGetValue("CardNo", out var c1);
                    mp.TryGetValue("PayCode", out var c2);
                    var card = (!string.IsNullOrWhiteSpace(c1) ? c1 : (c2 ?? "")).Trim();
                    var shortId = card.TrimStart('0');
                    if (string.IsNullOrEmpty(shortId)) shortId = card;
                    if (string.IsNullOrEmpty(shortId)) continue;

                    var minPrefix = pTime.Length >= 16 ? pTime[..16] : punchDt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                    if (!seenMinuteKeys.Add($"{shortId}|{minPrefix}")) continue;

                    mp.TryGetValue("inout", out var rawInOut);
                    machineBySn.TryGetValue(sn, out var mach);
                    var mName = mach?.Name ?? "Biometric Machine";
                    var deviceLabel = !string.IsNullOrWhiteSpace(mName) ? $"{mName} ({sn})" : $"Biometric-{sn}";

                    periodItems.Add((card, shortId, punchDt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), punchDt, MapVerifyInOut(rawInOut), mName, sn, deviceLabel, null, null));
                }
            }
        }

        if (periodItems.Count == 0) return result;

        var employees = new List<HRAttendanceMVC.Domain.Enities.Employee>();
        var existingSqlKeys = new HashSet<(int EmployeeId, DateTime Date)>();
        var shiftEndTime = AutoCheckOutCutoffIst;

        try
        {
            using var scope = serviceProvider.CreateScope();
            var db = scope.ServiceProvider.GetService<AppDbContext>();
            if (db != null)
            {
                var allowedHrIds = await GetOrgHrIdsAsync(db, orgId);
                employees = await db.Employees.AsNoTracking()
                    .Where(e => e.IsActive && allowedHrIds.Contains(e.HrUserId))
                    .ToListAsync();

                var empIds = employees.Select(e => e.Id).ToList();
                if (empIds.Count > 0)
                {
                    var attQuery = db.Attendances.AsNoTracking()
                        .Where(a => empIds.Contains(a.EmployeeId) && a.AttendanceDate >= minDate.Date);
                    if (exactDate.HasValue)
                    {
                        var d = exactDate.Value.Date;
                        attQuery = attQuery.Where(a => a.AttendanceDate == d);
                    }
                    else if (selectedMonth == 0)
                    {
                        attQuery = attQuery.Where(a => a.AttendanceDate.Year == selectedYear);
                    }
                    else
                    {
                        attQuery = attQuery.Where(a => a.AttendanceDate.Year == selectedYear && a.AttendanceDate.Month == selectedMonth);
                    }

                    foreach (var pair in await attQuery.Select(a => new { a.EmployeeId, Date = a.AttendanceDate.Date }).ToListAsync())
                    {
                        existingSqlKeys.Add((pair.EmployeeId, pair.Date));
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error loading employees/attendances for biometric history org {OrgId}", orgId);
        }

        var now = TimeHelper.NowFrom(_timeProvider);
        var deviceUserNameByKey = BuildDeviceUserNameLookup(deviceUsers, mdbEmployees);

        var matchedInputs = new List<(string CardNo, string RawUserId, string PunchTime, string MachineName, string SerialNo, BiometricStoredPunch? Ref, string? UserName)>();
        var unmatchedItems = new List<(string ShortId, string CardNo, DateTime PunchDt, string Inout, string DeviceLabel, string? UserName)>();

        foreach (var item in periodItems)
        {
            var emp = employees.Count > 0 ? MatchEmployee(employees, item.CardNo, item.RawUserId, deviceUserNameByKey, item.UserName) : null;
            if (emp != null)
            {
                if (!existingSqlKeys.Contains((emp.Id, item.PunchDt.Date))
                    || item.PunchDt.Date == now.Date
                    || (item.Ref != null && !item.Ref.SyncedToAttendance))
                {
                    matchedInputs.Add((item.CardNo, item.RawUserId, item.PunchTimeStr, item.MachineName, item.SerialNo, item.Ref, item.UserName));
                }
                continue;
            }

            if (includeUnmatchedRows)
            {
                var rawKey = (!string.IsNullOrWhiteSpace(item.RawUserId) ? item.RawUserId : item.CardNo).Trim();
                var shortId = rawKey.TrimStart('0');
                if (string.IsNullOrEmpty(shortId)) shortId = rawKey;
                if (!string.IsNullOrEmpty(shortId))
                {
                    unmatchedItems.Add((shortId, item.CardNo, item.PunchDt, item.Inout, item.DeviceLabel, item.UserName));
                }
            }
        }

        if (matchedInputs.Count > 0 || unmatchedItems.Count > 0)
        {
            // Also pass period items when unmatched exist so any stale misattributed SQL row on this date can be self-healed
            var reconcileInputs = matchedInputs.Count > 0
                ? matchedInputs
                : periodItems.Select(x => (x.CardNo, x.RawUserId, x.PunchTimeStr, x.MachineName, x.SerialNo, x.Ref, x.UserName)).ToList();
            var syncedRefs = await ReconcileBiometricAttendanceAsync(orgId, reconcileInputs, deviceUsers, serviceProvider, mdbEmployees);
            if (syncedRefs > 0)
            {
                await sem.WaitAsync();
                try
                {
                    var latestPunches = ReadJson(GetPunchesFile(orgId), new List<BiometricStoredPunch>());
                    var syncedIds = matchedInputs
                        .Where(m => m.Ref != null && m.Ref.SyncedToAttendance)
                        .Select(m => m.Ref!.Id)
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    bool changed = false;
                    foreach (var lp in latestPunches)
                    {
                        if (syncedIds.Contains(lp.Id) && !lp.SyncedToAttendance)
                        {
                            lp.SyncedToAttendance = true;
                            changed = true;
                        }
                    }
                    if (changed) WriteJson(GetPunchesFile(orgId), latestPunches);
                }
                finally
                {
                    sem.Release();
                }
            }
        }

        if (!includeUnmatchedRows || unmatchedItems.Count == 0)
        {
            return result;
        }

        foreach (var grp in unmatchedItems.GroupBy(x => (Key: x.ShortId.ToLowerInvariant(), x.PunchDt.Date)))
        {
            var ordered = grp.OrderBy(x => x.PunchDt).ToList();
            var targetDate = grp.Key.Date;
            var shortId = ordered[0].ShortId;
            var cardNo = ordered[0].CardNo;
            var firstBioTime = ordered[0].PunchDt.TimeOfDay;
            var lastBioTime = ordered[^1].PunchDt.TimeOfDay;
            var deviceLabel = ordered[^1].DeviceLabel;
            bool isEndOfDay = targetDate < now.Date || (targetDate == now.Date && now.TimeOfDay >= shiftEndTime);
            bool hasExplicitOut = ordered.Any(x => string.Equals(x.Inout, "OUT", StringComparison.OrdinalIgnoreCase));
            TimeSpan? checkOut = (lastBioTime > firstBioTime && (isEndOfDay || hasExplicitOut)) ? lastBioTime : null;

            string? resolvedName = !IsPlaceholderDeviceName(ordered[0].UserName) ? ordered[0].UserName!.Trim() : null;
            if (string.IsNullOrWhiteSpace(resolvedName)
                && !deviceUserNameByKey.TryGetValue(shortId, out resolvedName)
                && !string.IsNullOrWhiteSpace(cardNo))
            {
                deviceUserNameByKey.TryGetValue(cardNo, out resolvedName);
            }

            var displayName = !string.IsNullOrWhiteSpace(resolvedName) ? resolvedName.Trim() : $"User {shortId}";
            var nameParts = displayName.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            var firstName = nameParts.Length > 0 ? nameParts[0] : displayName;
            var lastName = nameParts.Length > 1 ? nameParts[1] : "";

            result.Add(new HRAttendanceMVC.Domain.Enities.Attendance
            {
                Id = 0,
                EmployeeId = 0,
                Employee = new HRAttendanceMVC.Domain.Enities.Employee
                {
                    Id = 0,
                    EmployeeSerialNumber = shortId,
                    FirstName = firstName,
                    LastName = lastName,
                    Department = "Biometric Machine",
                    Designation = "Device User",
                    HrUserId = orgId,
                    IsActive = true
                },
                AttendanceDate = targetDate,
                Status = DomainStatusNames.AttendancePresent,
                CheckIn = firstBioTime,
                CheckOut = checkOut,
                PunchSource = DomainStatusNames.SourceBiometric,
                CheckInSource = DomainStatusNames.SourceBiometric,
                CheckOutSource = checkOut.HasValue ? DomainStatusNames.SourceBiometric : null,
                DeviceId = deviceLabel,
                Remarks = $"Biometric ({deviceLabel})"
            });
        }

        return result;
    }

    private static Dictionary<string, string> BuildDeviceUserNameLookup(
        List<BiometricDeviceUser> deviceUsers,
        List<Dictionary<string, string>>? mdbEmployees = null)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (mdbEmployees != null)
        {
            foreach (var me in mdbEmployees)
            {
                me.TryGetValue("EmpName", out var empName);
                if (IsPlaceholderDeviceName(empName)) continue;
                var cleanName = empName!.Trim();
                me.TryGetValue("CardNo", out var cardNo);
                me.TryGetValue("EmpCode", out var empCode);
                if (!string.IsNullOrWhiteSpace(cardNo))
                {
                    var c = cardNo.Trim();
                    map[c] = cleanName;
                    var sc = c.TrimStart('0');
                    if (!string.IsNullOrEmpty(sc)) map[sc] = cleanName;
                }
                if (!string.IsNullOrWhiteSpace(empCode))
                {
                    var ec = empCode.Trim();
                    map[ec] = cleanName;
                    var sec = ec.TrimStart('0');
                    if (!string.IsNullOrEmpty(sec)) map[sec] = cleanName;
                }
            }
        }

        foreach (var du in deviceUsers)
        {
            if (IsPlaceholderDeviceName(du.Name)) continue;
            var name = du.Name.Trim();
            if (!string.IsNullOrWhiteSpace(du.UserId)) map[du.UserId.Trim()] = name;
            if (!string.IsNullOrWhiteSpace(du.CardNo)) map[du.CardNo.Trim()] = name;
            var stripped = (du.UserId ?? du.CardNo ?? "").Trim().TrimStart('0');
            if (!string.IsNullOrEmpty(stripped)) map[stripped] = name;
        }
        return map;
    }

    private static string NormalizeEmployeeName(string? v) =>
        string.IsNullOrWhiteSpace(v) ? "" : string.Join(' ', v.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    private static bool IsPlaceholderDeviceName(string? name)
    {
        var clean = NormalizeEmployeeName(name);
        if (string.IsNullOrWhiteSpace(clean)) return true;
        if (string.Equals(clean, "Demo", StringComparison.OrdinalIgnoreCase)) return true;
        if (Regex.IsMatch(clean, @"^\d+$")) return true;
        if (Regex.IsMatch(clean, @"^User\s+\d+$", RegexOptions.IgnoreCase)) return true;
        return false;
    }

    private static bool IsEmployeeNameCompatible(HRAttendanceMVC.Domain.Enities.Employee emp, string deviceName)
    {
        var normDu = NormalizeEmployeeName(deviceName);
        if (string.IsNullOrEmpty(normDu) || IsPlaceholderDeviceName(normDu)) return false;

        if (string.Equals(NormalizeEmployeeName(emp.FullName), normDu, StringComparison.OrdinalIgnoreCase))
            return true;

        if (!normDu.Contains(' ') &&
            string.Equals(NormalizeEmployeeName(emp.FirstName), normDu, StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }

    private static List<string> BuildPunchCandidates(string? cardNo, string? rawUserId) =>
        new[] { cardNo, rawUserId, cardNo?.TrimStart('0'), rawUserId?.TrimStart('0') }
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static string? ResolveDeviceUserName(
        string? cardNo,
        string? rawUserId,
        Dictionary<string, string>? deviceUserNameByKey,
        string? explicitUserName)
    {
        if (!IsPlaceholderDeviceName(explicitUserName))
        {
            return explicitUserName!.Trim();
        }
        if (deviceUserNameByKey == null) return null;

        foreach (var cand in BuildPunchCandidates(cardNo, rawUserId))
        {
            if (deviceUserNameByKey.TryGetValue(cand, out var duName) && !IsPlaceholderDeviceName(duName))
            {
                return duName.Trim();
            }
        }
        return null;
    }

    private static bool MatchesSerialOrCodeCandidate(HRAttendanceMVC.Domain.Enities.Employee emp, List<string> candidates)
    {
        var values = new[] { emp.EmployeeSerialNumber, emp.EmployeeCode }
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v!.Trim())
            .ToList();

        foreach (var v in values)
        {
            var strippedV = v.TrimStart('0');
            foreach (var cand in candidates)
            {
                if (string.Equals(v, cand, StringComparison.OrdinalIgnoreCase)) return true;
                var strippedCand = cand.TrimStart('0');
                if (!string.IsNullOrEmpty(strippedV) && !string.IsNullOrEmpty(strippedCand) &&
                    string.Equals(strippedV, strippedCand, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static async Task<HashSet<int>> GetOrgHrIdsAsync(AppDbContext db, int orgId)
    {
        var ids = new HashSet<int> { orgId };
        var hrIds = await db.Users.AsNoTracking()
            .Where(u => u.Role == DomainStatusNames.RoleHR && (u.OrganizationAdminId == orgId || u.CreatedByUserId == orgId))
            .Select(u => u.Id)
            .ToListAsync();
        foreach (var id in hrIds) ids.Add(id);
        return ids;
    }

    private static HRAttendanceMVC.Domain.Enities.Employee? MatchEmployee(
        List<HRAttendanceMVC.Domain.Enities.Employee> employees,
        string? cardNo,
        string? rawUserId,
        Dictionary<string, string>? deviceUserNameByKey = null,
        string? explicitUserName = null)
    {
        var candidates = BuildPunchCandidates(cardNo, rawUserId);
        if (candidates.Count == 0) return null;

        // Gather all employees whose EmployeeSerialNumber matches (exact trimmed first, then leading-zero-stripped)
        var serialMatches = new List<HRAttendanceMVC.Domain.Enities.Employee>();
        foreach (var cand in candidates)
        {
            foreach (var e in employees)
            {
                if (!string.IsNullOrWhiteSpace(e.EmployeeSerialNumber) &&
                    string.Equals(e.EmployeeSerialNumber.Trim(), cand, StringComparison.OrdinalIgnoreCase) &&
                    !serialMatches.Any(x => x.Id == e.Id))
                {
                    serialMatches.Add(e);
                }
            }
        }

        if (serialMatches.Count == 0)
        {
            foreach (var cand in candidates)
            {
                var strippedCand = cand.TrimStart('0');
                if (string.IsNullOrEmpty(strippedCand)) continue;
                foreach (var e in employees)
                {
                    if (!string.IsNullOrWhiteSpace(e.EmployeeSerialNumber) &&
                        string.Equals(e.EmployeeSerialNumber.Trim().TrimStart('0'), strippedCand, StringComparison.OrdinalIgnoreCase) &&
                        !serialMatches.Any(x => x.Id == e.Id))
                    {
                        serialMatches.Add(e);
                    }
                }
            }
        }

        var deviceName = ResolveDeviceUserName(cardNo, rawUserId, deviceUserNameByKey, explicitUserName);

        // When a real biometric user name is known, require BOTH Serial Number AND Name compatibility
        if (!string.IsNullOrEmpty(deviceName))
        {
            var normDu = NormalizeEmployeeName(deviceName);

            if (serialMatches.Count > 0)
            {
                var exactSerialAndFullName = serialMatches
                    .Where(e => string.Equals(NormalizeEmployeeName(e.FullName), normDu, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (exactSerialAndFullName.Count == 1) return exactSerialAndFullName[0];

                if (!normDu.Contains(' '))
                {
                    var serialAndFirstName = serialMatches
                        .Where(e => string.Equals(NormalizeEmployeeName(e.FirstName), normDu, StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    if (serialAndFirstName.Count == 1) return serialAndFirstName[0];
                }

                // Serial belongs to an employee whose name does NOT match device user name (e.g. Anju vs Saroj):
                // Do NOT attribute to Anju. Only match an employee with unassigned serial if unambiguous.
            }

            var unassignedPool = employees.Where(e => string.IsNullOrWhiteSpace(e.EmployeeSerialNumber)).ToList();
            var fullNameMatches = unassignedPool
                .Where(e => string.Equals(NormalizeEmployeeName(e.FullName), normDu, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (fullNameMatches.Count == 1) return fullNameMatches[0];

            if (!normDu.Contains(' '))
            {
                var firstNameMatches = unassignedPool
                    .Where(e => string.Equals(NormalizeEmployeeName(e.FirstName), normDu, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (firstNameMatches.Count == 1) return firstNameMatches[0];
            }

            return null;
        }

        // No device name available: allow only an unambiguous single serial match
        return serialMatches.Count == 1 ? serialMatches[0] : null;
    }

    private static string NormalizePunchTime(string? raw)
    {
        var s = (raw ?? "").Trim().Replace('T', ' ');
        if (s.Length >= 19 && DateTime.TryParse(s[..19], out var dt))
            return dt.ToString("yyyy-MM-dd HH:mm:ss");
        if (DateTime.TryParse(s, out var dt2))
            return dt2.ToString("yyyy-MM-dd HH:mm:ss");
        return TimeHelper.Now.ToString("yyyy-MM-dd HH:mm:ss");
    }

    public static List<BiometricIncomingPunch> ParseFlexiblePayload(
        string? raw,
        string defaultSn,
        string remoteIp,
        string sourceLabel,
        string token = "")
    {
        var text = (raw ?? "").Trim();
        if (string.IsNullOrEmpty(text)) return new List<BiometricIncomingPunch>();

        if (text.StartsWith('{') || text.StartsWith('['))
        {
            try
            {
                using var doc = JsonDocument.Parse(text);
                var root = doc.RootElement;
                var topToken = token;
                var topSn = defaultSn;

                if (root.ValueKind == JsonValueKind.Object)
                {
                    if (root.TryGetProperty("token", out var tokEl)) topToken = tokEl.ToString();
                    if (root.TryGetProperty("sn", out var snEl)) topSn = snEl.ToString();
                }

                IEnumerable<JsonElement> arr;
                if (root.ValueKind == JsonValueKind.Array)
                    arr = root.EnumerateArray();
                else if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("record", out var recEl) && recEl.ValueKind == JsonValueKind.Array)
                    arr = recEl.EnumerateArray();
                else if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("logs", out var logEl) && logEl.ValueKind == JsonValueKind.Array)
                    arr = logEl.EnumerateArray();
                else
                    arr = new[] { root };

                var items = new List<BiometricIncomingPunch>();
                foreach (var r in arr)
                {
                    if (r.ValueKind != JsonValueKind.Object) continue;
                    var uid = GetFirstString(r, "enrollid", "enrollId", "userId", "user_id", "pin", "cardNo", "CardNo", "employeeCode", "id");
                    if (string.IsNullOrWhiteSpace(uid)) continue;

                    var uName = GetFirstString(r, "employeeName", "empName", "EmpName", "userName", "UserName", "name", "Name");
                    var time = GetFirstString(r, "time", "punchTime", "PunchDatetime", "checktime", "io_time", "attTime", "datetime");
                    var inout = GetFirstString(r, "inout", "mode", "status", "io_mode", "type");
                    var sn = GetFirstString(r, "sn", "serialNo", "device_id", "deviceId", "device");
                    var tok = GetFirstString(r, "token");

                    items.Add(new BiometricIncomingPunch
                    {
                        UserId = uid,
                        CardNo = NormalizeCard(uid),
                        UserName = uName,
                        PunchTime = !string.IsNullOrWhiteSpace(time) ? NormalizePunchTime(time) : TimeHelper.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                        Inout = MapVerifyInOut(inout),
                        SerialNo = !string.IsNullOrWhiteSpace(sn) ? sn : topSn,
                        Token = !string.IsNullOrWhiteSpace(tok) ? tok : topToken,
                        RemoteIp = remoteIp,
                        Source = sourceLabel
                    });
                }
                return items;
            }
            catch
            {
                return new List<BiometricIncomingPunch>();
            }
        }

        return ParseAdmsLines(text, defaultSn, remoteIp);
    }

    private static string GetFirstString(JsonElement obj, params string[] keys)
    {
        foreach (var k in keys)
        {
            if (obj.TryGetProperty(k, out var val) && val.ValueKind != JsonValueKind.Null && val.ValueKind != JsonValueKind.Undefined)
            {
                var s = val.ToString();
                if (!string.IsNullOrWhiteSpace(s)) return s.Trim();
            }
        }
        return "";
    }

    private static List<BiometricIncomingPunch> ParseAdmsLines(string body, string sn, string remoteIp)
    {
        var lines = (body ?? "").Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0);
        var outList = new List<BiometricIncomingPunch>();
        foreach (var line in lines)
        {
            var parts = line.Split('\t');
            if (parts.Length >= 2 && Regex.IsMatch(parts[1], @"\d{4}-\d{2}-\d{2}"))
            {
                outList.Add(new BiometricIncomingPunch
                {
                    UserId = parts[0].Trim(),
                    CardNo = NormalizeCard(parts[0]),
                    PunchTime = NormalizePunchTime(parts[1]),
                    Inout = parts.Length >= 3 ? MapVerifyInOut(parts[2]) : "IN",
                    SerialNo = sn ?? "",
                    RemoteIp = remoteIp,
                    Source = "Remote ADMS Push"
                });
            }
        }
        return outList;
    }

    private async Task<(bool Ok, string DeviceSerial, string DeviceTime, int TotalOnDevice, List<BiometricDeviceUser> Users, List<BiometricIncomingPunch> Logs, string? Error)> PullFkDirectAsync(
        string cleanIp, int port, string serialNo, bool skipUsers = false)
    {
        if (!OperatingSystem.IsWindows())
            return (false, "", "", 0, new List<BiometricDeviceUser>(), new List<BiometricIncomingPunch>(), "FK direct pull requires Windows host");

        var script = ResolveScriptPath("pull_fk.ps1");
        if (script == null)
            return (false, "", "", 0, new List<BiometricDeviceUser>(), new List<BiometricIncomingPunch>(), "pull_fk.ps1 not found");

        var ipLock = _ipPullLocks.GetOrAdd($"{cleanIp}:{port}", _ => new SemaphoreSlim(1, 1));
        await ipLock.WaitAsync();
        JsonElement? rootOpt;
        try
        {
            var args = new List<string> { "-Ip", cleanIp, "-Port", port.ToString(), "-SerialNo", serialNo, "-MaxLogs", "5000" };
            if (skipUsers) args.Add("-SkipUsers");

            rootOpt = await RunPowerShellJsonAsync(
                "powershell.exe",
                script,
                args.ToArray(),
                90000);
        }
        finally
        {
            ipLock.Release();
        }

        if (rootOpt == null)
            return (false, "", "", 0, new List<BiometricDeviceUser>(), new List<BiometricIncomingPunch>(), $"Machine {cleanIp}:{port} se connect nahi ho paya.");

        var root = rootOpt.Value;
        var ok = root.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True;
        if (!ok)
        {
            var err = root.TryGetProperty("error", out var errEl) ? errEl.GetString() : $"Machine {cleanIp}:{port} se connect nahi ho paya.";
            return (false, "", "", 0, new List<BiometricDeviceUser>(), new List<BiometricIncomingPunch>(), err);
        }

        var devSn = root.TryGetProperty("deviceSerial", out var snEl) ? (snEl.GetString() ?? "") : "";
        var devTime = root.TryGetProperty("deviceTime", out var dtEl) ? (dtEl.GetString() ?? "") : "";
        var total = root.TryGetProperty("totalOnDevice", out var totEl) && totEl.TryGetInt32(out var t) ? t : 0;

        var users = new List<BiometricDeviceUser>();
        if (root.TryGetProperty("users", out var usersEl) && usersEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var u in usersEl.EnumerateArray())
            {
                var uid = GetFirstString(u, "userId");
                if (!string.IsNullOrEmpty(uid))
                {
                    users.Add(new BiometricDeviceUser
                    {
                        UserId = uid,
                        CardNo = NormalizeCard(uid),
                        Name = GetFirstString(u, "name")
                    });
                }
            }
        }

        var logs = new List<BiometricIncomingPunch>();
        if (root.TryGetProperty("logs", out var logsEl))
        {
            IEnumerable<JsonElement> arr = logsEl.ValueKind == JsonValueKind.Array
                ? logsEl.EnumerateArray().AsEnumerable()
                : (logsEl.ValueKind == JsonValueKind.Object ? new[] { logsEl } : Array.Empty<JsonElement>());

            foreach (var l in arr)
            {
                var uid = GetFirstString(l, "userId");
                if (string.IsNullOrEmpty(uid)) continue;
                logs.Add(new BiometricIncomingPunch
                {
                    UserId = uid,
                    CardNo = NormalizeCard(uid),
                    PunchTime = NormalizePunchTime(GetFirstString(l, "punchTime")),
                    Inout = MapVerifyInOut(GetFirstString(l, "inout")),
                    SerialNo = GetFirstString(l, "serialNo"),
                    RemoteIp = cleanIp,
                    Source = "Direct Machine"
                });
            }
        }

        return (true, devSn, devTime, total, users, logs, null);
    }

    private static bool IsPrivateLanIp(string? ip)
    {
        var s = NormalizeIpStr(ip);
        if (string.IsNullOrEmpty(s)) return false;
        if (string.Equals(s, "localhost", StringComparison.OrdinalIgnoreCase)) return true;
        if (!System.Net.IPAddress.TryParse(s, out var addr)) return false;
        if (System.Net.IPAddress.IsLoopback(addr)) return true;
        if (addr.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = addr.GetAddressBytes();
            if (bytes[0] == 10) return true;
            if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) return true;
            if (bytes[0] == 192 && bytes[1] == 168) return true;
            if (bytes[0] == 169 && bytes[1] == 254) return true;
        }
        return false;
    }

    private bool HasActivePushOrBridge(BiometricMachineConfig machine)
    {
        var st = machine.LastStatus ?? "";
        if (!st.StartsWith("Online", StringComparison.OrdinalIgnoreCase) &&
            !st.StartsWith("Connected (Sync Bridge", StringComparison.OrdinalIgnoreCase) &&
            !st.StartsWith("Connected (ADMS", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (DateTime.TryParseExact(machine.LastSeen, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var seen)
            || DateTime.TryParse(machine.LastSeen, out seen))
        {
            var now = TimeHelper.NowFrom(_timeProvider);
            return Math.Abs((now - seen).TotalMinutes) <= 3.0;
        }

        return false;
    }

    private BiometricVerifyResult BuildUnreachableOrBridgeFallback(
        BiometricMachineConfig machine,
        string cleanIp,
        string defaultStatus,
        string defaultMessage)
    {
        if (HasActivePushOrBridge(machine))
        {
            return new BiometricVerifyResult
            {
                Connected = true,
                FromBridgeOrPush = true,
                Status = string.IsNullOrWhiteSpace(machine.LastStatus) ? "Online (Sync Bridge)" : machine.LastStatus,
                Message = $"Connected via Sync Bridge / Cloud Push (Last seen: {machine.LastSeen})."
            };
        }

        if (IsPrivateLanIp(cleanIp) && ResolveScriptPath("pull_fk.ps1") == null)
        {
            return new BiometricVerifyResult
            {
                Connected = false,
                Waiting = true,
                Status = "Waiting for Sync Bridge / Push",
                Message = $"Machine saved! Cloud server cannot directly reach LAN IP {cleanIp} — run Start-BiometricSync.bat on your office PC or set Cloud Push URL on the device."
            };
        }

        return new BiometricVerifyResult
        {
            Connected = false,
            Status = defaultStatus,
            Message = defaultMessage
        };
    }

    public async Task<BiometricVerifyResult> VerifyAndSyncMachineAsync(
        int orgId,
        BiometricMachineConfig machine,
        IServiceProvider? serviceProvider = null,
        bool callerHoldsOrgLock = false,
        bool skipUsersIfCached = false)
    {
        var snLow = (machine.SerialNo ?? "").Trim().ToLowerInvariant();
        var cleanIp = NormalizeIpStr(machine.Ip);
        var settings = GetSettings(orgId);
        var hasLocalMdb = OperatingSystem.IsWindows() && File.Exists(settings.MdbPath);

        if (!string.IsNullOrEmpty(cleanIp))
        {
            var isRealtime = Regex.IsMatch($"{machine.Brand} {machine.Model}", @"realtime|rs9|fk|ebkn", RegexOptions.IgnoreCase);
            var port = machine.Port > 0 ? machine.Port : (isRealtime ? 5005 : 4370);

            if (isRealtime || port == 5005)
            {
                if (OperatingSystem.IsWindows())
                {
                    if (HasActivePushOrBridge(machine) && IsPrivateLanIp(cleanIp))
                    {
                        return BuildUnreachableOrBridgeFallback(machine, cleanIp, "Not Connected (Unreachable / Busy)", "");
                    }

                    var hasCachedUsers = skipUsersIfCached && File.Exists(GetDeviceUsersFile(orgId)) && new FileInfo(GetDeviceUsersFile(orgId)).Length > 10;
                    var resPull = await PullFkDirectAsync(cleanIp, port, machine.SerialNo ?? "", hasCachedUsers);
                    if (resPull.Ok)
                    {
                        if (resPull.Users.Count > 0)
                        {
                            if (callerHoldsOrgLock) SaveDeviceUsersUnlocked(orgId, resPull.Users);
                            else
                            {
                                var sem = GetOrgLock(orgId);
                                await sem.WaitAsync();
                                try { SaveDeviceUsersUnlocked(orgId, resPull.Users); } finally { sem.Release(); }
                            }
                        }

                        var saved = await SaveCustomPunchesInternalAsync(orgId, resPull.Logs, machine.SerialNo, machine.Token, cleanIp, serviceProvider, callerHoldsOrgLock);
                        var snNote = (!string.IsNullOrWhiteSpace(resPull.DeviceSerial) && !string.Equals(resPull.DeviceSerial.Trim(), (machine.SerialNo ?? "").Trim(), StringComparison.OrdinalIgnoreCase))
                            ? $" (Device SN: {resPull.DeviceSerial})"
                            : "";
                        return new BiometricVerifyResult
                        {
                            Connected = true,
                            Status = "Connected (LAN Direct)",
                            Message = $"Connected directly to {cleanIp}:{port}{snNote}! {resPull.TotalOnDevice} logs ({saved.Added} new)."
                        };
                    }

                    if (hasLocalMdb)
                    {
                        var mdb = await SyncRealtimeMdbAsync(orgId, force: true);
                        if (mdb.Ok)
                        {
                            var mdMatch = mdb.MachineDetails.FirstOrDefault(md =>
                                md.TryGetValue("MachineIp", out var mip) && mip.Trim().Equals(snLow, StringComparison.OrdinalIgnoreCase));
                            if (mdMatch != null && (!mdMatch.TryGetValue("pwd", out var pwd) || string.IsNullOrWhiteSpace(pwd) || NormalizeIpStr(pwd) == cleanIp))
                            {
                                return new BiometricVerifyResult
                                {
                                    Connected = true,
                                    Status = "Connected (Realtime App)",
                                    Message = "Connected with Laptop Realtime App!"
                                };
                            }
                        }
                    }

                    return BuildUnreachableOrBridgeFallback(
                        machine,
                        cleanIp,
                        "Not Connected (Unreachable / Busy)",
                        resPull.Error ?? $"Machine {cleanIp}:{port} se connect nahi ho paya.");
                }
                else
                {
                    if (HasActivePushOrBridge(machine) && IsPrivateLanIp(cleanIp))
                    {
                        return BuildUnreachableOrBridgeFallback(machine, cleanIp, "Not Connected (Unreachable)", "");
                    }

                    var tcpOk = await ProbePortAsync(cleanIp, port, 2500);
                    return tcpOk
                        ? new BiometricVerifyResult { Connected = true, Status = "Connected (TCP)", Message = $"Connected to {cleanIp}:{port}" }
                        : BuildUnreachableOrBridgeFallback(machine, cleanIp, "Not Connected (Unreachable)", $"Cannot reach {cleanIp}:{port} from cloud server.");
                }
            }

            if (port == 4370 || Regex.IsMatch(machine.Brand ?? "", @"essl|zk", RegexOptions.IgnoreCase))
            {
                if (HasActivePushOrBridge(machine) && IsPrivateLanIp(cleanIp))
                {
                    return BuildUnreachableOrBridgeFallback(machine, cleanIp, "Not Connected (Unreachable)", "");
                }

                var zk = await ZKTecoTcpPuller.PullLogsAsync(cleanIp, port, machine.SerialNo ?? "", 3500);
                if (zk.Ok)
                {
                    foreach (var l in zk.Logs)
                    {
                        l.RemoteIp = cleanIp;
                        l.Source = "Direct Machine (ZK)";
                    }
                    var saved = await SaveCustomPunchesInternalAsync(orgId, zk.Logs, machine.SerialNo, machine.Token, cleanIp, serviceProvider, callerHoldsOrgLock);
                    return new BiometricVerifyResult
                    {
                        Connected = true,
                        Status = "Connected (LAN Direct)",
                        Message = $"Connected directly to {cleanIp}:{port}! {zk.TotalOnDevice} logs found ({saved.Added} new)."
                    };
                }

                return BuildUnreachableOrBridgeFallback(
                    machine,
                    cleanIp,
                    (zk.Error ?? "").Contains("mismatch", StringComparison.OrdinalIgnoreCase)
                        ? "Not Connected (Wrong Serial)"
                        : "Not Connected (Unreachable)",
                    zk.Error ?? $"Cannot reach {cleanIp}:{port}");
            }

            var okPort = await ProbePortAsync(cleanIp, port, 2500);
            return okPort
                ? new BiometricVerifyResult { Connected = true, Status = "Connected (LAN)", Message = $"Connected to {cleanIp}:{port}" }
                : BuildUnreachableOrBridgeFallback(machine, cleanIp, "Not Connected (Unreachable)", $"Cannot reach {cleanIp}:{port}");
        }

        if (hasLocalMdb)
        {
            var mdb = await SyncRealtimeMdbAsync(orgId, force: true);
            if (mdb.Ok)
            {
                var mdMatch = mdb.MachineDetails.Any(md => md.TryGetValue("MachineIp", out var mip) && mip.Trim().Equals(snLow, StringComparison.OrdinalIgnoreCase));
                var punchMatch = mdb.Punches.Any(p => p.TryGetValue("DeviceIp_SRNo", out var psn) && psn.Trim().Equals(snLow, StringComparison.OrdinalIgnoreCase));
                if (mdMatch || punchMatch)
                {
                    return new BiometricVerifyResult
                    {
                        Connected = true,
                        Status = "Connected (Realtime App)",
                        Message = "Connected with Laptop Realtime App!"
                    };
                }
            }
        }

        return new BiometricVerifyResult
        {
            Connected = false,
            Waiting = true,
            Status = "Waiting for Machine Data",
            Message = "Machine saved! Abhi data nahi aaya hai — jab machine server URL par push karegi tab \"Connected\" ho jayegi."
        };
    }

    public async Task<BiometricDashboardPayload> BuildDashboardPayloadAsync(
        int orgId,
        bool forceSync,
        int httpPort,
        IServiceProvider serviceProvider)
    {
        var sem = GetOrgLock(orgId);
        await sem.WaitAsync();
        List<BiometricMachineConfig> savedMachines;
        List<BiometricStoredPunch> customPunches;
        List<BiometricDeviceUser> deviceUsers;
        try
        {
            savedMachines = ReadJson(GetMachinesFile(orgId), new List<BiometricMachineConfig>());
            customPunches = ReadJson(GetPunchesFile(orgId), new List<BiometricStoredPunch>());
            deviceUsers = ReadJson(GetDeviceUsersFile(orgId), new List<BiometricDeviceUser>());
        }
        finally
        {
            sem.Release();
        }

        var settings = GetSettings(orgId);
        var hasLocalMdb = OperatingSystem.IsWindows() && File.Exists(settings.MdbPath);
        var activeMachines = savedMachines.Where(m => m.Enabled).ToList();

        var serverInfo = new BiometricServerInfo
        {
            HttpPort = httpPort,
            PushPort = settings.PushPort,
            PushListenerActive = PushListenerActive,
            PushListenerError = PushListenerError,
            LocalIPs = GetLocalIPs()
        };

        if (activeMachines.Count == 0)
        {
            return new BiometricDashboardPayload
            {
                Ok = true,
                RequireSetup = true,
                ServerTime = FormatNow(),
                SyncedAt = null,
                DbAvailable = false,
                DbError = null,
                LocalWindowsHost = hasLocalMdb,
                ServerInfo = serverInfo,
                Machines = savedMachines,
                PacketLogs = _packetLogs.Reverse().ToList(),
                PendingDevices = GetPendingDevicesList(savedMachines)
            };
        }

        var mdb = hasLocalMdb
            ? await SyncRealtimeMdbAsync(orgId, forceSync)
            : new MdbCacheEntry { Ok = true, SyncedAt = FormatNow() };

        // Load HR Employees for this org so real employee names/departments appear
        var hrEmployees = new List<HRAttendanceMVC.Domain.Enities.Employee>();
        try
        {
            using var scope = serviceProvider.CreateScope();
            var db = scope.ServiceProvider.GetService<AppDbContext>();
            if (db != null)
            {
                var allowedHrIds = await GetOrgHrIdsAsync(db, orgId);
                hrEmployees = await db.Employees.AsNoTracking()
                    .Where(e => e.IsActive && allowedHrIds.Contains(e.HrUserId))
                    .OrderBy(e => e.FirstName)
                    .ToListAsync();
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not load HR employees for Biometric Dashboard org {OrgId}", orgId);
        }

        var empByKey = new Dictionary<string, BiometricEmployeeView>(StringComparer.OrdinalIgnoreCase);

        // 1. Seed with device_users from machine
        foreach (var du in deviceUsers)
        {
            var card = string.IsNullOrEmpty(du.CardNo) ? du.UserId : du.CardNo;
            var rec = new BiometricEmployeeView
            {
                Empid = du.UserId,
                EmpName = string.IsNullOrWhiteSpace(du.Name) ? $"User {du.UserId}" : du.Name,
                EmpCode = card,
                CardNo = card,
                Dept_Names = "-",
                Desig_names = "-"
            };
            empByKey[du.UserId] = rec;
            if (!string.IsNullOrEmpty(du.CardNo)) empByKey[du.CardNo] = rec;
            var stripped = card.TrimStart('0');
            if (!string.IsNullOrEmpty(stripped)) empByKey[stripped] = rec;
        }

        // 2. Merge MDB employees
        foreach (var e in mdb.Employees)
        {
            e.TryGetValue("CardNo", out var cardNo);
            e.TryGetValue("EmpCode", out var empCode);
            e.TryGetValue("EmpName", out var empName);
            e.TryGetValue("Empid", out var empid);
            e.TryGetValue("Dept_Names", out var dept);
            e.TryGetValue("Desig_names", out var desig);

            var keys = new[] { cardNo, empCode, cardNo?.TrimStart('0'), empCode?.TrimStart('0') }
                .Where(k => !string.IsNullOrWhiteSpace(k))
                .Distinct(StringComparer.OrdinalIgnoreCase);

            foreach (var k in keys!)
            {
                empByKey.TryGetValue(k!, out var existingRec);
                var useName = !string.IsNullOrWhiteSpace(empName) && empName != cardNo && empName != "Demo"
                    ? empName
                    : (existingRec?.EmpName ?? empName ?? $"User {k}");

                empByKey[k!] = new BiometricEmployeeView
                {
                    Empid = empid ?? k!,
                    EmpName = useName!,
                    EmpCode = empCode ?? cardNo ?? k!,
                    CardNo = cardNo ?? empCode ?? k!,
                    Dept_Names = string.IsNullOrWhiteSpace(dept) ? "-" : dept!,
                    Desig_names = string.IsNullOrWhiteSpace(desig) ? "-" : desig!
                };
            }
        }

        // 3. Merge HR portal Employees (takes priority for Name, Department, Designation!)
        var hrByNormName = new Dictionary<string, HRAttendanceMVC.Domain.Enities.Employee>(StringComparer.OrdinalIgnoreCase);
        var hrDupNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var he in hrEmployees)
        {
            var normFullName = string.Join(' ', (he.FullName ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            if (!string.IsNullOrEmpty(normFullName))
            {
                if (!hrByNormName.TryAdd(normFullName, he)) hrDupNames.Add(normFullName);
            }

            var serial = (he.EmployeeSerialNumber ?? "").Trim();
            if (string.IsNullOrEmpty(serial)) continue;

            var normSerial = NormalizeCard(serial);
            var stripped = serial.TrimStart('0');
            var rec = new BiometricEmployeeView
            {
                Empid = he.Id.ToString(),
                EmpName = he.FullName ?? "",
                EmpCode = serial,
                SerialNumber = serial,
                CardNo = !string.IsNullOrEmpty(normSerial) ? normSerial! : serial,
                Dept_Names = string.IsNullOrWhiteSpace(he.Department) ? "-" : he.Department,
                Desig_names = string.IsNullOrWhiteSpace(he.Designation) ? "-" : he.Designation
            };
            void AssignIfCompatible(string mapKey, BiometricEmployeeView view, HRAttendanceMVC.Domain.Enities.Employee hrEmp)
            {
                if (string.IsNullOrWhiteSpace(mapKey)) return;
                if (empByKey.TryGetValue(mapKey, out var existingRec) &&
                    !IsPlaceholderDeviceName(existingRec.EmpName) &&
                    !IsEmployeeNameCompatible(hrEmp, existingRec.EmpName))
                {
                    return;
                }
                empByKey[mapKey] = view;
            }

            AssignIfCompatible(serial, rec, he);
            if (!string.IsNullOrEmpty(normSerial)) AssignIfCompatible(normSerial, rec, he);
            if (!string.IsNullOrEmpty(stripped)) AssignIfCompatible(stripped, rec, he);
        }

        foreach (var existingKvp in empByKey.ToList())
        {
            var existingName = string.Join(' ', (existingKvp.Value.EmpName ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            if (!string.IsNullOrEmpty(existingName) && !hrDupNames.Contains(existingName) && hrByNormName.TryGetValue(existingName, out var matchedHe))
            {
                var serial = !string.IsNullOrWhiteSpace(matchedHe.EmployeeSerialNumber) ? matchedHe.EmployeeSerialNumber.Trim() : existingKvp.Value.SerialNumber;
                existingKvp.Value.EmpName = matchedHe.FullName;
                if (!string.IsNullOrWhiteSpace(serial))
                {
                    existingKvp.Value.SerialNumber = serial;
                    existingKvp.Value.EmpCode = serial;
                }
                if (string.IsNullOrWhiteSpace(existingKvp.Value.Dept_Names) || existingKvp.Value.Dept_Names == "-")
                    existingKvp.Value.Dept_Names = string.IsNullOrWhiteSpace(matchedHe.Department) ? "-" : matchedHe.Department;
                if (string.IsNullOrWhiteSpace(existingKvp.Value.Desig_names) || existingKvp.Value.Desig_names == "-")
                    existingKvp.Value.Desig_names = string.IsNullOrWhiteSpace(matchedHe.Designation) ? "-" : matchedHe.Designation;
            }
        }

        // Strict MDB machine serial matching
        var mdbSnSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var mdbIpBySn = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (hasLocalMdb && mdb.Ok)
        {
            foreach (var md in mdb.MachineDetails)
            {
                if (md.TryGetValue("MachineIp", out var mdSn) && !string.IsNullOrWhiteSpace(mdSn))
                {
                    mdbSnSet.Add(mdSn.Trim());
                    if (md.TryGetValue("pwd", out var pwd) && !string.IsNullOrWhiteSpace(pwd))
                        mdbIpBySn[mdSn.Trim()] = NormalizeIpStr(pwd);
                }
            }
            foreach (var p in mdb.Punches)
            {
                if (p.TryGetValue("DeviceIp_SRNo", out var pSn) && !string.IsNullOrWhiteSpace(pSn))
                    mdbSnSet.Add(pSn.Trim());
            }
        }

        var mdbSnToActiveMachine = new Dictionary<string, BiometricMachineConfig>(StringComparer.OrdinalIgnoreCase);
        if (hasLocalMdb && mdb.Ok)
        {
            foreach (var m in activeMachines)
            {
                var snLow = (m.SerialNo ?? "").Trim();
                if (string.IsNullOrEmpty(snLow) || !mdbSnSet.Contains(snLow)) continue;
                if (!string.IsNullOrWhiteSpace(m.Ip) && mdbIpBySn.TryGetValue(snLow, out var mdbIp) && NormalizeIpStr(m.Ip) != mdbIp)
                    continue;
                mdbSnToActiveMachine[snLow] = m;
            }
        }

        var mergedMachines = savedMachines.Select(m =>
        {
            var copy = new BiometricMachineConfig
            {
                Id = m.Id,
                Name = m.Name,
                Location = m.Location,
                Brand = m.Brand,
                Model = m.Model,
                SerialNo = m.SerialNo,
                Mode = m.Mode,
                Ip = m.Ip,
                Port = m.Port,
                Token = m.Token,
                Enabled = m.Enabled,
                Notes = m.Notes,
                LastStatus = m.LastStatus,
                LastSeen = m.LastSeen
            };
            if (!copy.Enabled)
            {
                copy.LastStatus = "Disabled";
            }
            else if (hasLocalMdb && mdb.Ok && mdbSnToActiveMachine.ContainsKey((copy.SerialNo ?? "").Trim()))
            {
                copy.LastStatus = "Connected (Realtime App)";
                copy.LastSeen = mdb.SyncedAt ?? copy.LastSeen;
            }
            else if (string.IsNullOrWhiteSpace(copy.LastStatus))
            {
                copy.LastStatus = !string.IsNullOrWhiteSpace(copy.Ip) ? "Not Connected" : "Waiting for Machine Data";
            }
            return copy;
        }).ToList();

        var activeBySn = new Dictionary<string, BiometricMachineConfig>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in activeMachines)
        {
            var sn = (m.SerialNo ?? "").Trim();
            if (!string.IsNullOrEmpty(sn)) activeBySn[sn] = m;
        }

        var allPunches = new List<BiometricPunchView>();
        var mdbPunchesToSync = new List<BiometricPunchView>();
        var seenMdbKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var matchedMachineIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (hasLocalMdb && mdb.Ok)
        {
            foreach (var p in mdb.Punches)
            {
                p.TryGetValue("DeviceIp_SRNo", out var sn);
                sn = (sn ?? "").Trim();
                if (!mdbSnToActiveMachine.TryGetValue(sn, out var mach)) continue;

                matchedMachineIds.Add(mach.Id);
                p.TryGetValue("CardNo", out var c1);
                p.TryGetValue("PayCode", out var c2);
                var card = (!string.IsNullOrWhiteSpace(c1) ? c1 : (c2 ?? "")).Trim();
                var shortCard = card.TrimStart('0');
                if (string.IsNullOrEmpty(shortCard)) shortCard = card;

                empByKey.TryGetValue(card, out var emp);
                if (emp == null) empByKey.TryGetValue(shortCard, out emp);

                var empName = emp != null && !string.IsNullOrWhiteSpace(emp.EmpName) && emp.EmpName != card
                    ? emp.EmpName
                    : $"User {shortCard}";

                p.TryGetValue("PunchDatetime", out var pTime);
                pTime ??= "";
                var minPrefix = pTime.Length >= 16 ? pTime[..16] : pTime;
                seenMdbKeys.Add($"{shortCard}|{minPrefix}");

                p.TryGetValue("Tran_MachineRawPunchId", out var rawId);
                p.TryGetValue("inout", out var rawInOut);
                p.TryGetValue("ISManual", out var isManual);

                var view = new BiometricPunchView
                {
                    Id = $"mdb-{rawId}",
                    MachineId = mach.Id,
                    CardNo = card,
                    ShortId = shortCard,
                    EmpName = empName,
                    Department = emp?.Dept_Names ?? "-",
                    Designation = emp?.Desig_names ?? "-",
                    PunchTime = pTime,
                    Inout = MapVerifyInOut(rawInOut),
                    SerialNo = !string.IsNullOrWhiteSpace(mach.SerialNo) ? mach.SerialNo : (string.IsNullOrEmpty(sn) ? "-" : sn),
                    MachineName = !string.IsNullOrWhiteSpace(mach.Name) ? mach.Name : "Biometric Machine",
                    Location = !string.IsNullOrWhiteSpace(mach.Location) ? mach.Location : "Office",
                    Source = isManual == "Y" ? "Realtime App (Manual)" : "Realtime App"
                };
                allPunches.Add(view);
                mdbPunchesToSync.Add(view);
            }
        }

        if (mdbPunchesToSync.Count > 0)
        {
            await SyncMdbPunchesToAttendanceDbAsync(orgId, mdbPunchesToSync, serviceProvider, mdb.Ok ? mdb.Employees : null);
        }

        if (customPunches.Count > 0)
        {
            var todayStr = TimeHelper.NowFrom(_timeProvider).ToString("yyyy-MM-dd");
            if (customPunches.Any(p => !p.SyncedToAttendance || p.PunchTime.StartsWith(todayStr, StringComparison.Ordinal)))
            {
                await sem.WaitAsync();
                try
                {
                    var latestPunches = ReadJson(GetPunchesFile(orgId), new List<BiometricStoredPunch>());
                    var syncedCount = await SyncPunchesToAttendanceDbAsync(orgId, latestPunches, serviceProvider);
                    if (syncedCount > 0) WriteJson(GetPunchesFile(orgId), latestPunches);
                }
                finally
                {
                    sem.Release();
                }
            }
        }

        foreach (var cp in customPunches)
        {
            var sn = (cp.SerialNo ?? "").Trim();
            activeBySn.TryGetValue(sn, out var mach);
            mach ??= activeMachines.FirstOrDefault(x => x.Id == cp.MachineId);
            if (mach == null) continue;

            var card = (!string.IsNullOrWhiteSpace(cp.CardNo) ? cp.CardNo : cp.RawUserId).Trim();
            var shortCard = card.TrimStart('0');
            if (string.IsNullOrEmpty(shortCard)) shortCard = card;

            var minPrefix = cp.PunchTime.Length >= 16 ? cp.PunchTime[..16] : cp.PunchTime;
            if (seenMdbKeys.Contains($"{shortCard}|{minPrefix}")) continue;

            empByKey.TryGetValue(card, out var emp);
            if (emp == null) empByKey.TryGetValue(shortCard, out emp);

            var empName = emp != null && !IsPlaceholderDeviceName(emp.EmpName) && emp.EmpName != card
                ? emp.EmpName
                : (!IsPlaceholderDeviceName(cp.UserName) ? cp.UserName.Trim() : $"User {shortCard}");

            allPunches.Add(new BiometricPunchView
            {
                Id = cp.Id,
                MachineId = mach.Id,
                CardNo = card,
                ShortId = shortCard,
                EmpName = empName,
                Department = emp?.Dept_Names ?? "-",
                Designation = emp?.Desig_names ?? "-",
                PunchTime = cp.PunchTime,
                Inout = MapVerifyInOut(cp.Inout),
                SerialNo = !string.IsNullOrWhiteSpace(mach.SerialNo) ? mach.SerialNo : (string.IsNullOrEmpty(sn) ? "-" : sn),
                MachineName = !string.IsNullOrWhiteSpace(mach.Name) ? mach.Name : (!string.IsNullOrWhiteSpace(cp.MachineName) ? cp.MachineName : $"Machine ({sn})"),
                Location = !string.IsNullOrWhiteSpace(mach.Location) ? mach.Location : (!string.IsNullOrWhiteSpace(cp.Location) ? cp.Location : "Remote"),
                Source = string.IsNullOrWhiteSpace(cp.Source) ? "Direct Machine" : cp.Source
            });
        }

        allPunches.Sort((a, b) => string.Compare(b.PunchTime, a.PunchTime, StringComparison.Ordinal));

        var countByMach = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var latestByMach = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in allPunches)
        {
            var k = !string.IsNullOrEmpty(p.MachineId) ? p.MachineId : (p.SerialNo ?? "").ToLowerInvariant();
            countByMach[k] = countByMach.GetValueOrDefault(k) + 1;
            if (!latestByMach.ContainsKey(k)) latestByMach[k] = p.PunchTime;
        }

        foreach (var m in mergedMachines)
        {
            var cnt = countByMach.GetValueOrDefault(m.Id, countByMach.GetValueOrDefault((m.SerialNo ?? "").ToLowerInvariant()));
            m.PunchCount = !m.Enabled ? 0 : cnt;
            if (m.Enabled)
            {
                if (latestByMach.TryGetValue(m.Id, out var lp) || latestByMach.TryGetValue((m.SerialNo ?? "").ToLowerInvariant(), out lp))
                    m.LastPunch = lp;
            }
        }

        // Build deduplicated Employees list combining MDB, DeviceUsers, and HR Employees
        var empOutMap = new Dictionary<string, BiometricEmployeeView>(StringComparer.OrdinalIgnoreCase);
        if (matchedMachineIds.Count > 0)
        {
            foreach (var e in mdb.Employees)
            {
                e.TryGetValue("CardNo", out var cardNo);
                e.TryGetValue("EmpCode", out var empCode);
                e.TryGetValue("EmpName", out var empName);
                e.TryGetValue("Empid", out var empid);
                e.TryGetValue("Dept_Names", out var dept);
                e.TryGetValue("Desig_names", out var desig);
                var shortId = (cardNo ?? empCode ?? "").TrimStart('0');
                empByKey.TryGetValue(cardNo ?? "", out var match);
                if (match == null && !string.IsNullOrEmpty(shortId)) empByKey.TryGetValue(shortId, out match);

                var key = (cardNo ?? empCode ?? empid ?? "").Trim();
                if (!string.IsNullOrEmpty(key))
                {
                    empOutMap[key] = match ?? new BiometricEmployeeView
                    {
                        Empid = empid ?? key,
                        EmpCode = empCode ?? key,
                        CardNo = cardNo ?? key,
                        EmpName = empName ?? $"User {key}",
                        Dept_Names = string.IsNullOrWhiteSpace(dept) ? "-" : dept!,
                        Desig_names = string.IsNullOrWhiteSpace(desig) ? "-" : desig!
                    };
                }
            }
        }
        else
        {
            foreach (var du in deviceUsers)
            {
                var card = string.IsNullOrEmpty(du.CardNo) ? du.UserId : du.CardNo;
                empByKey.TryGetValue(card, out var match);
                empOutMap[du.UserId] = match ?? new BiometricEmployeeView
                {
                    Empid = du.UserId,
                    EmpCode = card,
                    CardNo = card,
                    EmpName = string.IsNullOrWhiteSpace(du.Name) ? $"User {du.UserId}" : du.Name,
                    Dept_Names = "-",
                    Desig_names = "-"
                };
            }
        }

        foreach (var he in hrEmployees)
        {
            var serial = (he.EmployeeSerialNumber ?? "").Trim();
            var normSerial = NormalizeCard(serial);
            bool alreadyMapped = empOutMap.Values.Any(v =>
                !IsPlaceholderDeviceName(v.EmpName) &&
                IsEmployeeNameCompatible(he, v.EmpName));

            if (!alreadyMapped)
            {
                var mapKey = (!string.IsNullOrEmpty(serial) && !empOutMap.ContainsKey(serial)) ? serial : $"emp-{he.Id}";
                empOutMap[mapKey] = new BiometricEmployeeView
                {
                    Empid = he.Id.ToString(),
                    EmpCode = serial,
                    SerialNumber = serial,
                    CardNo = !string.IsNullOrEmpty(normSerial) ? normSerial! : (!string.IsNullOrEmpty(serial) ? serial : "-"),
                    EmpName = he.FullName ?? "",
                    Dept_Names = string.IsNullOrWhiteSpace(he.Department) ? "-" : he.Department,
                    Desig_names = string.IsNullOrWhiteSpace(he.Designation) ? "-" : he.Designation
                };
            }
        }

        return new BiometricDashboardPayload
        {
            Ok = true,
            RequireSetup = false,
            ServerTime = FormatNow(),
            SyncedAt = mdb.SyncedAt ?? FormatNow(),
            DbAvailable = hasLocalMdb ? mdb.Ok : true,
            DbError = hasLocalMdb ? mdb.Error : null,
            LocalWindowsHost = hasLocalMdb,
            ServerInfo = serverInfo,
            Employees = empOutMap.Values.ToList(),
            Machines = mergedMachines,
            Punches = allPunches,
            PacketLogs = _packetLogs.Reverse().ToList(),
            PendingDevices = GetPendingDevicesList(savedMachines)
        };
    }

    public async Task<BiometricDashboardPayload> SyncOrgMachinesAsync(int orgId, int httpPort, IServiceProvider serviceProvider)
    {
        bool bridgeResyncQueued = false;
        var sem = GetOrgLock(orgId);
        await sem.WaitAsync();
        try
        {
            var machines = ReadJson(GetMachinesFile(orgId), new List<BiometricMachineConfig>());
            bool changed = false;
            foreach (var m in machines)
            {
                if (!m.Enabled) continue;

                var cleanIp = NormalizeIpStr(m.Ip);
                if (HasActivePushOrBridge(m) && (string.IsNullOrWhiteSpace(cleanIp) || IsPrivateLanIp(cleanIp)))
                {
                    m.ResyncToken = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString();
                    bridgeResyncQueued = true;
                    changed = true;
                    LogPacket("Bridge Resync", $"Queued full resync for {m.Name} (SN={m.SerialNo}) via Sync Now");
                    continue;
                }

                if (string.IsNullOrWhiteSpace(cleanIp)) continue;
                var check = await VerifyAndSyncMachineAsync(orgId, m, serviceProvider, callerHoldsOrgLock: true);
                m.LastStatus = check.Status;
                if (check.Connected && !check.FromBridgeOrPush) m.LastSeen = FormatNow();
                changed = true;
            }
            if (changed) WriteJson(GetMachinesFile(orgId), machines);

            var punchesFile = GetPunchesFile(orgId);
            var storedPunches = ReadJson(punchesFile, new List<BiometricStoredPunch>());
            if (storedPunches.Count > 0)
            {
                var syncedCount = await SyncPunchesToAttendanceDbAsync(orgId, storedPunches, serviceProvider, forceRecentDays: 7);
                if (syncedCount > 0) WriteJson(punchesFile, storedPunches);
            }
        }
        finally
        {
            sem.Release();
        }

        var payload = await BuildDashboardPayloadAsync(orgId, forceSync: true, httpPort, serviceProvider);
        payload.SyncNote = bridgeResyncQueued
            ? "Sync Now queued full Bridge resync for missed records (updates within ~10s)."
            : "Synced with biometric machine(s).";
        return payload;
    }

    public async Task<(bool Ok, bool Connected, bool Waiting, string Message, string? Error, BiometricMachineConfig? Machine)> SaveOrUpdateMachineAsync(
        int orgId,
        BiometricMachineRequest input,
        IServiceProvider serviceProvider)
    {
        var serialNo = (input.SerialNo ?? "").Trim();
        if (string.IsNullOrEmpty(serialNo))
            return (false, false, false, "", "Machine Serial Number is required", null);

        var sem = GetOrgLock(orgId);
        await sem.WaitAsync();
        BiometricMachineConfig machine;
        try
        {
            var machines = ReadJson(GetMachinesFile(orgId), new List<BiometricMachineConfig>());
            var existing = machines.FirstOrDefault(x =>
                (!string.IsNullOrEmpty(input.Id) && x.Id == input.Id) ||
                string.Equals((x.SerialNo ?? "").Trim(), serialNo, StringComparison.OrdinalIgnoreCase));

            var brand = string.IsNullOrWhiteSpace(input.Brand) ? "Realtime" : input.Brand.Trim();
            var model = string.IsNullOrWhiteSpace(input.Model) ? "RS9w" : input.Model.Trim();
            var defaultPort = Regex.IsMatch($"{brand} {model}", @"realtime|rs9|fk|ebkn", RegexOptions.IgnoreCase) ? 5005 : 4370;

            var preserveBridge = existing != null && HasActivePushOrBridge(existing);
            machine = new BiometricMachineConfig
            {
                Id = existing?.Id ?? (!string.IsNullOrWhiteSpace(input.Id) ? input.Id : "m-" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString("x")),
                Name = !string.IsNullOrWhiteSpace(input.Name) ? input.Name.Trim() : $"{brand} {model}".Trim(),
                Location = string.IsNullOrWhiteSpace(input.Location) ? "Main Office" : input.Location.Trim(),
                Brand = brand,
                Model = model,
                SerialNo = serialNo,
                Mode = string.IsNullOrWhiteSpace(input.Mode) ? "auto" : input.Mode,
                Ip = NormalizeIpStr(input.Ip),
                Port = input.Port is > 0 ? input.Port.Value : defaultPort,
                Token = existing?.Token ?? MakeToken(),
                Enabled = true,
                Notes = (input.Notes ?? "").Trim(),
                LastStatus = preserveBridge ? existing!.LastStatus : "Checking...",
                LastSeen = preserveBridge ? existing!.LastSeen : FormatNow()
            };

            var idx = machines.FindIndex(x => x.Id == machine.Id);
            if (idx >= 0) machines[idx] = machine;
            else machines.Add(machine);
            WriteJson(GetMachinesFile(orgId), machines);

            var verify = await VerifyAndSyncMachineAsync(orgId, machine, serviceProvider, callerHoldsOrgLock: true);
            var refreshed = ReadJson(GetMachinesFile(orgId), new List<BiometricMachineConfig>());
            var savedEntry = refreshed.FirstOrDefault(x => x.Id == machine.Id) ?? machine;
            savedEntry.LastStatus = verify.Status;
            if (verify.Connected && !verify.FromBridgeOrPush) savedEntry.LastSeen = FormatNow();
            WriteJson(GetMachinesFile(orgId), refreshed);

            LogPacket("Machine Setup", $"{savedEntry.Brand} {savedEntry.Model} (SN: {savedEntry.SerialNo}) -> {savedEntry.LastStatus}");
            return (true, verify.Connected, verify.Waiting, verify.Message, null, savedEntry);
        }
        finally
        {
            sem.Release();
        }
    }

    public async Task<BiometricMachineConfig?> ToggleMachineAsync(int orgId, string id, bool enabled)
    {
        var sem = GetOrgLock(orgId);
        await sem.WaitAsync();
        try
        {
            var machines = ReadJson(GetMachinesFile(orgId), new List<BiometricMachineConfig>());
            var m = machines.FirstOrDefault(x => x.Id == id);
            if (m == null) return null;
            m.Enabled = enabled;
            m.LastStatus = enabled ? "Connected" : "Disabled";
            WriteJson(GetMachinesFile(orgId), machines);
            return m;
        }
        finally
        {
            sem.Release();
        }
    }

    public async Task DeleteMachineAsync(int orgId, string id)
    {
        var sem = GetOrgLock(orgId);
        await sem.WaitAsync();
        try
        {
            var machines = ReadJson(GetMachinesFile(orgId), new List<BiometricMachineConfig>())
                .Where(m => m.Id != id)
                .ToList();
            WriteJson(GetMachinesFile(orgId), machines);
        }
        finally
        {
            sem.Release();
        }
    }

    public async Task<(bool Ok, string Message, long LatencyMs)> TestMachineConnectionAsync(int orgId, string? id, string? ip, int? port)
    {
        if (string.IsNullOrWhiteSpace(ip))
            return (false, "IP address / host is required for connection test", 0);

        var cleanIp = NormalizeIpStr(ip);
        var targetPort = port is > 0 ? port.Value : 5005;
        var sw = Stopwatch.StartNew();
        bool ok = await ProbePortAsync(cleanIp, targetPort, 3500);
        sw.Stop();

        var message = ok
            ? $"Connected to {cleanIp}:{targetPort} ({sw.ElapsedMilliseconds} ms)"
            : $"Timeout or failed reaching {cleanIp}:{targetPort} (check power / Wi-Fi / LAN cable)";

        if (!string.IsNullOrWhiteSpace(id))
        {
            var sem = GetOrgLock(orgId);
            await sem.WaitAsync();
            try
            {
                var machines = ReadJson(GetMachinesFile(orgId), new List<BiometricMachineConfig>());
                var m = machines.FirstOrDefault(x => x.Id == id);
                if (m != null)
                {
                    m.LastStatus = ok ? $"Connected ({sw.ElapsedMilliseconds}ms)" : "Unreachable";
                    m.LastSeen = FormatNow();
                    WriteJson(GetMachinesFile(orgId), machines);
                }
            }
            finally
            {
                sem.Release();
            }
        }

        return (ok, message, sw.ElapsedMilliseconds);
    }

    public async Task<(bool Ok, int Added, int TotalOnDevice, string DeviceTime, string? Error)> PullMachineNowAsync(
        int orgId,
        BiometricPullRequest req,
        IServiceProvider serviceProvider)
    {
        if (string.IsNullOrWhiteSpace(req.Ip))
            return (false, 0, 0, "", "Machine IP required");

        var sem = GetOrgLock(orgId);
        await sem.WaitAsync();
        try
        {
            var machines = ReadJson(GetMachinesFile(orgId), new List<BiometricMachineConfig>());
            var m = machines.FirstOrDefault(x => x.Id == req.Id);
            var cleanIp = NormalizeIpStr(req.Ip);
            var targetPort = req.Port is > 0 ? req.Port.Value : (m?.Port > 0 ? m.Port : 5005);
            var serialNo = !string.IsNullOrWhiteSpace(req.SerialNo) ? req.SerialNo.Trim() : (m?.SerialNo ?? "").Trim();
            var brand = m?.Brand ?? (targetPort == 4370 ? "eSSL" : "Realtime");

            if (targetPort == 4370 || Regex.IsMatch(brand, @"essl|zk", RegexOptions.IgnoreCase))
            {
                var zk = await ZKTecoTcpPuller.PullLogsAsync(cleanIp, targetPort, serialNo, 4000);
                if (!zk.Ok)
                {
                    if (m != null)
                    {
                        var fb = BuildUnreachableOrBridgeFallback(m, cleanIp, "Not Connected (Unreachable / Busy)", zk.Error ?? "Pull failed");
                        if (fb.Connected)
                        {
                            return (true, 0, 0, "", null);
                        }
                        m.LastStatus = fb.Status;
                        WriteJson(GetMachinesFile(orgId), machines);
                        return (false, 0, 0, "", fb.Message);
                    }
                    return (false, 0, 0, "", zk.Error ?? "Pull failed");
                }

                foreach (var l in zk.Logs)
                {
                    l.RemoteIp = cleanIp;
                    l.Source = "Direct Machine";
                }
                var saved = await SaveCustomPunchesInternalAsync(orgId, zk.Logs, serialNo, m?.Token, cleanIp, serviceProvider, callerHoldsOrgLock: true);
                if (m != null)
                {
                    var refreshed = ReadJson(GetMachinesFile(orgId), new List<BiometricMachineConfig>());
                    var tm = refreshed.FirstOrDefault(x => x.Id == m.Id);
                    if (tm != null)
                    {
                        tm.LastStatus = "Connected (LAN)";
                        tm.LastSeen = FormatNow();
                        WriteJson(GetMachinesFile(orgId), refreshed);
                    }
                }
                LogPacket("LAN Direct Pull", $"{cleanIp}:{targetPort} -> {zk.TotalOnDevice} logs ({saved.Added} new)");
                return (true, saved.Added, zk.TotalOnDevice, "", null);
            }
            else
            {
                var resPull = await PullFkDirectAsync(cleanIp, targetPort, serialNo);
                if (!resPull.Ok)
                {
                    if (m != null)
                    {
                        var fb = BuildUnreachableOrBridgeFallback(m, cleanIp, "Not Connected (Unreachable / Busy)", resPull.Error ?? "Pull failed");
                        if (fb.Connected)
                        {
                            return (true, 0, 0, "", null);
                        }
                        m.LastStatus = fb.Status;
                        WriteJson(GetMachinesFile(orgId), machines);
                        return (false, 0, 0, "", fb.Message);
                    }
                    return (false, 0, 0, "", resPull.Error ?? "Pull failed");
                }

                if (resPull.Users.Count > 0)
                    SaveDeviceUsersUnlocked(orgId, resPull.Users);

                var saved = await SaveCustomPunchesInternalAsync(orgId, resPull.Logs, serialNo, m?.Token, cleanIp, serviceProvider, callerHoldsOrgLock: true);
                if (m != null)
                {
                    var refreshed = ReadJson(GetMachinesFile(orgId), new List<BiometricMachineConfig>());
                    var tm = refreshed.FirstOrDefault(x => x.Id == m.Id);
                    if (tm != null)
                    {
                        tm.LastStatus = "Connected (LAN)";
                        tm.LastSeen = FormatNow();
                        WriteJson(GetMachinesFile(orgId), refreshed);
                    }
                }
                LogPacket("LAN Direct Pull", $"{cleanIp}:{targetPort} -> {resPull.TotalOnDevice} logs ({saved.Added} new), Device Clock: {resPull.DeviceTime}");
                return (true, saved.Added, resPull.TotalOnDevice, resPull.DeviceTime, null);
            }
        }
        finally
        {
            sem.Release();
        }
    }

    public async Task<object> DetectLocalMdbAsync(int orgId)
    {
        var settings = GetSettings(orgId);
        if (!OperatingSystem.IsWindows() || !File.Exists(settings.MdbPath))
            return new { ok = false, error = "Local Realtime App database not found on this server." };

        var mdb = await SyncRealtimeMdbAsync(orgId, force: true);
        if (!mdb.Ok)
            return new { ok = false, error = mdb.Error ?? "Could not inspect local app" };

        var detected = mdb.MachineDetails.Select(md => new
        {
            serialNo = md.TryGetValue("MachineIp", out var sn) && !string.IsNullOrWhiteSpace(sn) ? sn : "RSS1800022061092",
            brand = "Realtime",
            model = md.TryGetValue("MachineType", out var mt) && !string.IsNullOrWhiteSpace(mt) ? mt : "RS9W",
            ip = md.TryGetValue("pwd", out var ip) && !string.IsNullOrWhiteSpace(ip) ? ip : "192.168.29.158",
            port = md.TryGetValue("Port", out var pStr) && int.TryParse(pStr, out var p) ? p : 5005,
            machineNo = md.TryGetValue("MachineNo", out var mno) && !string.IsNullOrWhiteSpace(mno) ? mno : "1"
        }).ToList();

        return new { ok = true, detected, employeeCount = mdb.Employees.Count, punchCount = mdb.Punches.Count };
    }

    public async Task<BiometricSettings> UpdateSettingsAsync(int orgId, BiometricSettingsRequest req)
    {
        var settings = GetSettings(orgId);
        if (!string.IsNullOrWhiteSpace(req.MdbPath))
            settings.MdbPath = req.MdbPath.Trim();
        WriteJson(GetSettingsFile(orgId), settings);
        await SyncRealtimeMdbAsync(orgId, force: true);
        return settings;
    }

    public List<BiometricMachineConfig> GetMachines(int orgId) =>
        ReadJson(GetMachinesFile(orgId), new List<BiometricMachineConfig>());

    public List<int> GetAllConfiguredOrgIds()
    {
        var baseDir = GetBaseDataDir();
        if (!Directory.Exists(baseDir)) return new List<int>();
        var list = new List<int>();
        foreach (var dir in Directory.GetDirectories(baseDir, "org_*"))
        {
            var name = Path.GetFileName(dir);
            if (int.TryParse(name.AsSpan(4), out var orgId))
                list.Add(orgId);
        }
        return list;
    }

    public List<BiometricBridgeMachineItem> GetBridgeMachines()
    {
        var items = new List<BiometricBridgeMachineItem>();
        foreach (var orgId in GetAllConfiguredOrgIds())
        {
            var machines = ReadJson(GetMachinesFile(orgId), new List<BiometricMachineConfig>());
            foreach (var m in machines)
            {
                if (!m.Enabled) continue;
                var isRealtime = Regex.IsMatch($"{m.Brand} {m.Model}", @"realtime|rs9|fk|ebkn", RegexOptions.IgnoreCase);
                var port = m.Port > 0 ? m.Port : (isRealtime ? 5005 : 4370);
                items.Add(new BiometricBridgeMachineItem
                {
                    OrgId = orgId,
                    MachineId = m.Id,
                    Name = m.Name,
                    Brand = m.Brand,
                    Model = m.Model,
                    SerialNo = m.SerialNo,
                    Ip = NormalizeIpStr(m.Ip),
                    Port = port,
                    ResyncToken = m.ResyncToken ?? ""
                });
            }
        }
        return items;
    }

    public async Task<(bool Ok, int Added, string Status)> ApplyBridgeSyncAsync(
        BiometricBridgeSyncRequest req,
        IServiceProvider serviceProvider)
    {
        if (req == null) return (false, 0, "Invalid payload");

        var orgId = req.OrgId;
        if (orgId <= 0)
        {
            var found = await FindMachineAcrossAllOrgsAsync(req.SerialNo, null);
            orgId = found.OrgId;
        }
        if (orgId <= 0) return (false, 0, "Machine not registered");

        var sem = GetOrgLock(orgId);
        await sem.WaitAsync();
        try
        {
            var machines = ReadJson(GetMachinesFile(orgId), new List<BiometricMachineConfig>());
            var sn = (req.SerialNo ?? "").Trim();
            var target = machines.FirstOrDefault(m =>
                m.Enabled &&
                ((!string.IsNullOrWhiteSpace(req.MachineId) && string.Equals(m.Id, req.MachineId, StringComparison.OrdinalIgnoreCase)) ||
                 (!string.IsNullOrWhiteSpace(sn) && string.Equals((m.SerialNo ?? "").Trim(), sn, StringComparison.OrdinalIgnoreCase))));

            if (target == null) return (false, 0, "Machine not found or disabled");

            if (req.Users is { Count: > 0 })
            {
                var duList = req.Users
                    .Where(u => !string.IsNullOrWhiteSpace(u.UserId))
                    .Select(u => new BiometricDeviceUser
                    {
                        UserId = u.UserId.Trim(),
                        CardNo = NormalizeCard(!string.IsNullOrWhiteSpace(u.CardNo) ? u.CardNo : u.UserId),
                        Name = u.Name?.Trim() ?? ""
                    })
                    .ToList();
                SaveDeviceUsersUnlocked(orgId, duList);
            }

            int added = 0;
            if (req.Connected)
            {
                target.LastStatus = "Online (Sync Bridge)";
                target.LastSeen = FormatNow();
                WriteJson(GetMachinesFile(orgId), machines);

                if (req.Punches is { Count: > 0 })
                {
                    var incoming = req.Punches
                        .Where(p => !string.IsNullOrWhiteSpace(p.UserId) || !string.IsNullOrWhiteSpace(p.CardNo))
                        .Select(p => new BiometricIncomingPunch
                        {
                            UserId = !string.IsNullOrWhiteSpace(p.UserId) ? p.UserId.Trim() : p.CardNo.Trim(),
                            CardNo = NormalizeCard(!string.IsNullOrWhiteSpace(p.CardNo) ? p.CardNo : p.UserId),
                            UserName = (p.UserName ?? "").Trim(),
                            PunchTime = NormalizePunchTime(p.PunchTime),
                            Inout = MapVerifyInOut(p.Inout),
                            SerialNo = target.SerialNo,
                            Token = target.Token,
                            RemoteIp = target.Ip,
                            Source = "Sync Bridge"
                        })
                        .ToList();

                    var res = await SaveCustomPunchesInternalAsync(
                        orgId,
                        incoming,
                        target.SerialNo,
                        target.Token,
                        target.Ip,
                        serviceProvider,
                        callerHoldsOrgLock: true);
                    added = res.Added;

                    // Keep Online (Sync Bridge) status & LastSeen current after SaveCustomPunchesInternalAsync
                    var refreshed = ReadJson(GetMachinesFile(orgId), new List<BiometricMachineConfig>());
                    var rm = refreshed.FirstOrDefault(x => x.Id == target.Id);
                    if (rm != null)
                    {
                        rm.LastStatus = "Online (Sync Bridge)";
                        rm.LastSeen = FormatNow();
                        WriteJson(GetMachinesFile(orgId), refreshed);
                    }
                }

                LogPacket("Sync Bridge", $"SN={target.SerialNo} online (+{added} punches)");
                return (true, added, target.LastStatus);
            }

            target.LastStatus = string.IsNullOrWhiteSpace(req.StatusMessage)
                ? "Not Connected (Unreachable / Busy)"
                : req.StatusMessage.Trim();
            WriteJson(GetMachinesFile(orgId), machines);
            return (true, 0, target.LastStatus);
        }
        finally
        {
            sem.Release();
        }
    }

    public async Task PollAllLanMachinesAsync(IServiceProvider serviceProvider, CancellationToken ct)
    {
        foreach (var orgId in GetAllConfiguredOrgIds())
        {
            if (ct.IsCancellationRequested) break;
            var sem = GetOrgLock(orgId);
            if (!await sem.WaitAsync(0, ct)) continue;
            try
            {
                var machines = ReadJson(GetMachinesFile(orgId), new List<BiometricMachineConfig>());
                var lanTargets = machines.Where(m => m.Enabled && !string.IsNullOrWhiteSpace(m.Ip)).ToList();

                if (lanTargets.Count > 0)
                {
                    bool changed = false;
                    foreach (var m in lanTargets)
                    {
                        if (ct.IsCancellationRequested) break;
                        var check = await VerifyAndSyncMachineAsync(orgId, m, serviceProvider, callerHoldsOrgLock: true, skipUsersIfCached: true);
                        if (m.LastStatus != check.Status)
                        {
                            m.LastStatus = check.Status;
                            changed = true;
                        }
                        if (check.Connected && !check.FromBridgeOrPush)
                        {
                            m.LastSeen = FormatNow();
                            changed = true;
                        }
                    }
                    if (changed) WriteJson(GetMachinesFile(orgId), machines);
                }

                // Ensure today's punches reconcile into SQL Attendances even if no new punches arrived (e.g. 11:00 PM IST cutoff reached)
                var storedPunches = ReadJson(GetPunchesFile(orgId), new List<BiometricStoredPunch>());
                if (storedPunches.Count > 0)
                {
                    var syncedCount = await SyncPunchesToAttendanceDbAsync(orgId, storedPunches, serviceProvider);
                    if (syncedCount > 0) WriteJson(GetPunchesFile(orgId), storedPunches);
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "LAN poll error for org {OrgId}", orgId);
            }
            finally
            {
                sem.Release();
            }
        }

        await AutoCheckOutOpenAttendancesAtCutoffAsync(serviceProvider, ct);
    }

    public async Task<int> AutoCheckOutOpenAttendancesAtCutoffAsync(IServiceProvider serviceProvider, CancellationToken ct = default)
    {
        if (serviceProvider == null) return 0;

        var now = TimeHelper.NowFrom(_timeProvider);
        var today = now.Date;
        var minDate = today.AddDays(-7);
        bool isTodayPastCutoff = now.TimeOfDay >= AutoCheckOutCutoffIst;

        try
        {
            using var scope = serviceProvider.CreateScope();
            var db = scope.ServiceProvider.GetService<AppDbContext>();
            if (db == null) return 0;

            var openAttendances = await db.Attendances
                .Include(a => a.Employee)
                .Where(a => a.CheckIn.HasValue
                    && !a.CheckOut.HasValue
                    && a.AttendanceDate >= minDate
                    && (a.AttendanceDate < today || (isTodayPastCutoff && a.AttendanceDate == today)))
                .ToListAsync(ct);

            if (openAttendances.Count == 0) return 0;

            // Load desktop work logs safely (table may not exist yet if Desktop API hasn't started)
            var desktopLogsByKey = new Dictionary<(int EmployeeId, DateTime Date), HRAttendanceMVC.Domain.Entities.DesktopWorkLog>();
            try
            {
                var dLogs = await db.DesktopWorkLogs
                    .AsNoTracking()
                    .Where(w => w.WorkDate >= minDate && w.WorkDate <= today)
                    .ToListAsync(ct);
                foreach (var dl in dLogs)
                {
                    desktopLogsByKey[(dl.EmployeeId, dl.WorkDate.Date)] = dl;
                }
            }
            catch
            {
                // DesktopWorkLogs table not present yet
            }

            // Build lookup of latest biometric punch time per (EmployeeId, Date) across configured orgs
            var bioLastTimeByKey = new Dictionary<(int EmployeeId, DateTime Date), TimeSpan>();
            var activeEmployees = openAttendances
                .Where(a => a.Employee != null)
                .Select(a => a.Employee!)
                .GroupBy(e => e.Id)
                .Select(g => g.First())
                .ToList();

            foreach (var orgId in GetAllConfiguredOrgIds())
            {
                var orgModes = await OrganizationAttendancePolicyHelper.GetModesForOrgAsync(db, orgId, ct);
                if (!orgModes.AllowBiometric) continue;

                var allowedHrIds = await GetOrgHrIdsAsync(db, orgId);
                var orgEmps = activeEmployees.Where(e => allowedHrIds.Contains(e.HrUserId)).ToList();
                if (orgEmps.Count == 0) continue;

                List<BiometricStoredPunch> punches;
                List<BiometricDeviceUser> deviceUsers;
                var sem = GetOrgLock(orgId);
                await sem.WaitAsync(ct);
                try
                {
                    punches = ReadJson(GetPunchesFile(orgId), new List<BiometricStoredPunch>());
                    deviceUsers = ReadJson(GetDeviceUsersFile(orgId), new List<BiometricDeviceUser>());
                }
                finally
                {
                    sem.Release();
                }

                var mdbEmps = (_mdbCache.TryGetValue(orgId, out var cMdb) && cMdb.Ok) ? cMdb.Employees : null;
                var duLookup = BuildDeviceUserNameLookup(deviceUsers, mdbEmps);
                foreach (var p in punches)
                {
                    if (!DateTime.TryParseExact(p.PunchTime, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)
                        && !DateTime.TryParse(p.PunchTime, out dt))
                        continue;
                    if (dt.Date < minDate || dt.Date > today) continue;

                    var emp = MatchEmployee(orgEmps, p.CardNo, p.RawUserId, duLookup, p.UserName);
                    if (emp == null) continue;

                    var key = (emp.Id, dt.Date);
                    if (!bioLastTimeByKey.TryGetValue(key, out var existingBio) || dt.TimeOfDay > existingBio)
                    {
                        bioLastTimeByKey[key] = dt.TimeOfDay;
                    }
                }
            }

            var modesByHrId = new Dictionary<int, OrgAttendanceModes>();
            int updated = 0;
            foreach (var att in openAttendances)
            {
                var hrId = att.Employee?.HrUserId ?? 0;
                if (!modesByHrId.TryGetValue(hrId, out var empModes))
                {
                    empModes = await OrganizationAttendancePolicyHelper.GetModesForOrgAsync(db, hrId, ct);
                    modesByHrId[hrId] = empModes;
                }

                var key = (att.EmployeeId, att.AttendanceDate.Date);
                TimeSpan? bestOut = null;
                string? outSource = null;

                if (empModes.AllowBiometric && bioLastTimeByKey.TryGetValue(key, out var bioTime) && bioTime > att.CheckIn!.Value)
                {
                    bestOut = bioTime;
                    outSource = DomainStatusNames.SourceBiometric;
                }

                if (empModes.AllowDesktop && desktopLogsByKey.TryGetValue(key, out var dLog))
                {
                    var desktopCandidate = dLog.ClockOutTime ?? dLog.LastActivityTime;
                    if (desktopCandidate.HasValue
                        && desktopCandidate.Value > att.CheckIn!.Value
                        && (!bestOut.HasValue || desktopCandidate.Value > bestOut.Value))
                    {
                        bestOut = desktopCandidate.Value;
                        outSource = "Desktop App";
                    }
                }

                if (!bestOut.HasValue) continue;
                if (att.AttendanceDate.Date == today && bestOut.Value > now.TimeOfDay)
                    bestOut = now.TimeOfDay;

                if (att.IsOnBreak && att.BreakStartTime.HasValue && bestOut.Value > att.BreakStartTime.Value)
                {
                    att.TotalBreakSeconds += (int)Math.Max(0, (bestOut.Value - att.BreakStartTime.Value).TotalSeconds);
                }
                att.IsOnBreak = false;
                att.BreakStartTime = null;
                att.CheckOut = bestOut.Value;
                att.CheckOutSource = outSource;
                att.PunchSource = (!string.IsNullOrEmpty(att.CheckInSource) && att.CheckInSource != outSource)
                    ? DomainStatusNames.SourceHybrid
                    : (outSource ?? att.PunchSource);
                db.Attendances.Update(att);
                updated++;
            }

            if (updated > 0)
            {
                await db.SaveChangesAsync(ct);
            }

            return updated;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error running 11:00 PM IST auto-checkout reconciliation");
            return 0;
        }
    }
}
