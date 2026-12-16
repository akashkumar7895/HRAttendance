using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace RealtimeSyncTool;

internal sealed class SyncSettings
{
    public string DeviceIp { get; set; } = "192.168.29.158";
    public int DevicePort { get; set; } = 5005;
    public string DeviceSerial { get; set; } = "RSS1800022061092";
    public int MachineNumber { get; set; } = 1;
    public string PortalUrl { get; set; } = "https://hrattendance.tryasp.net";
    public string BiometricApiKey { get; set; } = "HRAtt-Bio-2026-ChangeMeInProduction";
    public int PollIntervalSeconds { get; set; } = 10;
}

internal sealed class CloudMachineDto
{
    public int OrgId { get; set; }
    public string MachineId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Brand { get; set; } = "";
    public string Model { get; set; } = "";
    public string SerialNo { get; set; } = "";
    public string Ip { get; set; } = "";
    public int Port { get; set; } = 5005;
    public string ResyncToken { get; set; } = "";
}

internal sealed class CloudMachinesResponse
{
    public bool Ok { get; set; }
    public string ServerTime { get; set; } = "";
    public List<CloudMachineDto> Machines { get; set; } = new();
}

internal class Program
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static readonly HttpClient HttpClient = new() { Timeout = TimeSpan.FromSeconds(45) };
    private static readonly string CacheFile = Path.Combine(AppContext.BaseDirectory, "synced_logs.json");
    private static readonly Dictionary<string, DateTime> LastUsersSyncUtc = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> LastHandledResyncToken = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> StartupReconciledMachines = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, Dictionary<string, string>> CachedUsersByMachine = new(StringComparer.OrdinalIgnoreCase);
    private static HashSet<string> _syncedKeys = new(StringComparer.OrdinalIgnoreCase);

    private static async Task Main(string[] args)
    {
        Console.Title = "Realtime Biometric LAN-to-Cloud Bridge - HR Attendance";
        var settings = LoadSettings();

        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.WriteLine("==================================================================");
        Console.WriteLine("   REALTIME BIOMETRIC LAN-TO-CLOUD BRIDGE (100% READ-ONLY)       ");
        Console.WriteLine("==================================================================");
        Console.ResetColor();

        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine($"[*] Cloud Portal URL:    {settings.PortalUrl}");
        Console.WriteLine($"[*] Fallback Machine IP: {settings.DeviceIp}:{settings.DevicePort}");
        Console.WriteLine($"[*] Poll Interval:       {settings.PollIntervalSeconds}s");
        Console.WriteLine("[*] Safety Mode:         100% READ-ONLY (No machine data modified)");
        Console.ResetColor();
        Console.WriteLine("------------------------------------------------------------------");

        LoadSyncedCache();

        Console.Write("[1/2] Connecting to Cloud Portal API... ");
        bool cloudOk = await CheckCloudStatusAsync(settings);
        if (cloudOk)
        {
            Console.ForegroundColor = ConsoleColor.Green;
            Console.WriteLine("ONLINE (Ready)");
        }
        else
        {
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine("WARNING (Portal offline or slow, will retry)");
        }
        Console.ResetColor();

        Console.WriteLine("\n[2/2] Starting Biometric Bridge Loop (Press Ctrl+C to stop)...");
        Console.WriteLine("Watching for machines added by Admin/HR on the Cloud Portal...\n");

        int cycle = 0;
        while (true)
        {
            cycle++;
            try
            {
                var machines = await FetchConfiguredMachinesAsync(settings);
                if (machines == null)
                {
                    if (cycle % 6 == 1)
                    {
                        Console.ForegroundColor = ConsoleColor.Yellow;
                        Console.WriteLine($"[{DateTime.Now:hh:mm:ss tt}] Unable to fetch machine list from {settings.PortalUrl} (check internet or BiometricApiKey).");
                        Console.ResetColor();
                    }
                }
                else if (machines.Count == 0)
                {
                    if (cycle % 6 == 1)
                    {
                        Console.ForegroundColor = ConsoleColor.DarkYellow;
                        Console.WriteLine($"[{DateTime.Now:hh:mm:ss tt}] Waiting — no enabled machines found on portal yet. Add a machine in Biometric Live Data.");
                        Console.ResetColor();
                    }
                }
                else
                {
                    foreach (var machine in machines)
                    {
                        await SyncSingleMachineAsync(settings, machine, cycle);
                    }
                }
            }
            catch (Exception ex)
            {
                Console.ForegroundColor = ConsoleColor.Red;
                Console.WriteLine($"[{DateTime.Now:hh:mm:ss tt}] [Error] Bridge loop exception: {ex.Message}");
                Console.ResetColor();
            }

            await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(settings.PollIntervalSeconds, 5, 120)));
        }
    }

    private static SyncSettings LoadSettings()
    {
        var settings = new SyncSettings();
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "syncsettings.json"),
            Path.Combine(Directory.GetCurrentDirectory(), "syncsettings.json")
        };

        var file = candidates.FirstOrDefault(File.Exists);
        if (file != null)
        {
            try
            {
                var loaded = JsonSerializer.Deserialize<SyncSettings>(File.ReadAllText(file), JsonOpts);
                if (loaded != null) settings = loaded;
            }
            catch { }
        }

        var envKey = Environment.GetEnvironmentVariable("BIOMETRIC_API_KEY");
        if (!string.IsNullOrWhiteSpace(envKey)) settings.BiometricApiKey = envKey.Trim();

        var envPortal = Environment.GetEnvironmentVariable("PORTAL_URL");
        if (!string.IsNullOrWhiteSpace(envPortal)) settings.PortalUrl = envPortal.Trim();

        settings.PortalUrl = (settings.PortalUrl ?? "https://hrattendance.tryasp.net").Trim().TrimEnd('/');
        if (settings.PollIntervalSeconds < 5) settings.PollIntervalSeconds = 10;
        if (settings.MachineNumber <= 0) settings.MachineNumber = 1;
        return settings;
    }

    private static async Task<bool> CheckCloudStatusAsync(SyncSettings settings)
    {
        try
        {
            var res = await HttpClient.GetAsync($"{settings.PortalUrl}/api/biometric/status");
            return res.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<List<CloudMachineDto>?> FetchConfiguredMachinesAsync(SyncSettings settings)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{settings.PortalUrl}/api/biometric-live/bridge/machines");
            req.Headers.Add("X-Biometric-Key", settings.BiometricApiKey);

            using var res = await HttpClient.SendAsync(req);
            var body = await res.Content.ReadAsStringAsync();
            if (!res.IsSuccessStatusCode)
            {
                Console.ForegroundColor = ConsoleColor.Red;
                Console.WriteLine($"[{DateTime.Now:hh:mm:ss tt}] Cloud bridge auth/fetch error ({(int)res.StatusCode}): {body}");
                Console.ResetColor();
                return null;
            }

            var parsed = JsonSerializer.Deserialize<CloudMachinesResponse>(body, JsonOpts);
            return parsed?.Machines ?? new List<CloudMachineDto>();
        }
        catch
        {
            return null;
        }
    }

    private static async Task SyncSingleMachineAsync(SyncSettings settings, CloudMachineDto machine, int cycle)
    {
        var targetIp = !string.IsNullOrWhiteSpace(machine.Ip)
            ? machine.Ip.Trim()
            : settings.DeviceIp.Trim();

        if (string.IsNullOrWhiteSpace(targetIp))
        {
            return;
        }

        bool isRealtime = machine.Port == 5005
            || Regex.IsMatch($"{machine.Brand} {machine.Model}", @"realtime|rs9|fk|ebkn", RegexOptions.IgnoreCase);
        int targetPort = machine.Port > 0 ? machine.Port : (isRealtime ? 5005 : 4370);

        bool forceWebResync = !string.IsNullOrWhiteSpace(machine.ResyncToken)
            && (!LastHandledResyncToken.TryGetValue(machine.MachineId, out var seenTok)
                || !string.Equals(seenTok, machine.ResyncToken, StringComparison.Ordinal));
        bool initialStartupReconcile = !StartupReconciledMachines.Contains(machine.MachineId);

        bool needUsers = forceWebResync || initialStartupReconcile
            || !LastUsersSyncUtc.TryGetValue(machine.MachineId, out var lastUsersAt)
            || (DateTime.UtcNow - lastUsersAt).TotalMinutes >= 10;

        bool deviceConnected = false;
        string? statusMsg = null;
        string deviceTime = "";
        var users = new List<RealtimeDeviceUser>();
        var rawLogs = new List<RealtimeDeviceLog>();

        if (isRealtime)
        {
            int maxPull = forceWebResync ? 10000 : 5000;
            var pull = RealtimeSdkClient.PullLogs(targetIp, targetPort, settings.MachineNumber, includeUsers: needUsers, maxLogs: maxPull);
            if (pull.Ok)
            {
                deviceConnected = true;
                deviceTime = pull.DeviceTime;
                users = pull.Users;
                rawLogs = pull.Logs;
                if (needUsers && users.Count > 0)
                {
                    LastUsersSyncUtc[machine.MachineId] = DateTime.UtcNow;
                }
            }
            else
            {
                statusMsg = pull.Error;
            }
        }
        else
        {
            using var zk = new ZkClient(targetIp, targetPort);
            if (zk.Connect())
            {
                deviceConnected = true;
                var zkLogs = zk.ReadAttendanceLogs();
                rawLogs = zkLogs.Select(l => new RealtimeDeviceLog
                {
                    UserId = l.UserId,
                    PunchTime = l.PunchTime.ToString("yyyy-MM-dd HH:mm:ss"),
                    Inout = l.InOutMode == 1 ? "OUT" : "IN"
                }).ToList();
            }
            else
            {
                statusMsg = $"Cannot connect to ZK/eSSL machine at {targetIp}:{targetPort}";
            }
        }

        if (!deviceConnected)
        {
            if (cycle % 6 == 1)
            {
                Console.ForegroundColor = ConsoleColor.DarkYellow;
                Console.WriteLine($"[{DateTime.Now:hh:mm:ss tt}] {machine.Name} ({machine.SerialNo}) @ {targetIp}:{targetPort} offline: {statusMsg}");
                Console.ResetColor();
            }

            await PostBridgeSyncAsync(settings, machine, connected: false, statusMsg, "", null, null);
            return;
        }

        if (users.Count > 0)
        {
            var uMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var u in users)
            {
                if (!string.IsNullOrWhiteSpace(u.UserId) && !string.IsNullOrWhiteSpace(u.Name))
                    uMap[u.UserId.Trim()] = u.Name.Trim();
            }
            CachedUsersByMachine[machine.MachineId] = uMap;
        }
        CachedUsersByMachine.TryGetValue(machine.MachineId, out var nameByUserId);

        // On Web "Sync Now" (forceWebResync), re-upload last 30 days bypassing local cache.
        // On first bridge startup cycle, automatically reconcile last 3 days to catch any missed punches.
        string? resyncCutoff = null;
        if (forceWebResync)
        {
            resyncCutoff = DateTime.Now.Date.AddDays(-30).ToString("yyyy-MM-dd");
            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine($"[{DateTime.Now:hh:mm:ss tt}] [FORCE RESYNC] Web Sync Now requested for {machine.Name} ({machine.SerialNo}) — verifying last 30 days...");
            Console.ResetColor();
        }
        else if (initialStartupReconcile)
        {
            resyncCutoff = DateTime.Now.Date.AddDays(-3).ToString("yyyy-MM-dd");
        }

        var unsentLogs = new List<(string Key, RealtimeDeviceLog Log)>();
        foreach (var log in rawLogs)
        {
            var key = $"{machine.SerialNo}_{log.UserId}_{log.PunchTime}";
            bool inResyncWindow = resyncCutoff != null && string.Compare(log.PunchTime, resyncCutoff, StringComparison.Ordinal) >= 0;
            if (inResyncWindow || !_syncedKeys.Contains(key))
            {
                unsentLogs.Add((key, log));
            }
        }

        const int batchSize = 400;
        if (unsentLogs.Count == 0)
        {
            var ok = await PostBridgeSyncAsync(settings, machine, connected: true, null, deviceTime, users, null, nameByUserId);
            if (ok)
            {
                StartupReconciledMachines.Add(machine.MachineId);
                if (forceWebResync) LastHandledResyncToken[machine.MachineId] = machine.ResyncToken;
            }
            if (ok && cycle % 6 == 1)
            {
                Console.ForegroundColor = ConsoleColor.DarkGreen;
                Console.WriteLine($"[{DateTime.Now:hh:mm:ss tt}] Heartbeat OK -> {machine.Name} ({machine.SerialNo}) @ {targetIp}:{targetPort} | Device Logs: {rawLogs.Count}");
                Console.ResetColor();
            }
            return;
        }

        int totalSentOk = 0;
        bool allBatchesOk = true;
        for (int i = 0; i < unsentLogs.Count; i += batchSize)
        {
            var chunk = unsentLogs.Skip(i).Take(batchSize).ToList();
            var ok = await PostBridgeSyncAsync(
                settings,
                machine,
                connected: true,
                statusMsg: null,
                deviceTime: deviceTime,
                users: i == 0 ? users : null,
                punches: chunk.Select(c => c.Log).ToList(),
                nameByUserId: nameByUserId);

            if (!ok)
            {
                allBatchesOk = false;
                break;
            }

            foreach (var c in chunk)
            {
                _syncedKeys.Add(c.Key);
            }
            totalSentOk += chunk.Count;
        }

        if (allBatchesOk)
        {
            StartupReconciledMachines.Add(machine.MachineId);
            if (forceWebResync) LastHandledResyncToken[machine.MachineId] = machine.ResyncToken;
        }

        if (totalSentOk > 0)
        {
            SaveSyncedCache();
            Console.ForegroundColor = ConsoleColor.Green;
            Console.WriteLine($"[{DateTime.Now:hh:mm:ss tt}] [SYNCED] {machine.Name} ({machine.SerialNo}): +{totalSentOk} punch(es) sent to Cloud Portal!");
            Console.ResetColor();
        }
    }

    private static async Task<bool> PostBridgeSyncAsync(
        SyncSettings settings,
        CloudMachineDto machine,
        bool connected,
        string? statusMsg,
        string deviceTime,
        List<RealtimeDeviceUser>? users,
        List<RealtimeDeviceLog>? punches,
        Dictionary<string, string>? nameByUserId = null)
    {
        try
        {
            var payload = new
            {
                orgId = machine.OrgId,
                machineId = machine.MachineId,
                serialNo = machine.SerialNo,
                connected,
                statusMessage = statusMsg,
                deviceTime,
                users = users?.Select(u => new { u.UserId, u.CardNo, u.Name }).ToList(),
                punches = punches?.Select(p => new
                {
                    p.UserId,
                    CardNo = "",
                    UserName = (nameByUserId != null && nameByUserId.TryGetValue(p.UserId.Trim(), out var un)) ? un : "",
                    p.PunchTime,
                    p.Inout
                }).ToList()
            };

            var json = JsonSerializer.Serialize(payload, JsonOpts);
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{settings.PortalUrl}/api/biometric-live/bridge/sync")
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
            req.Headers.Add("X-Biometric-Key", settings.BiometricApiKey);

            using var res = await HttpClient.SendAsync(req);
            if (res.IsSuccessStatusCode)
            {
                return true;
            }

            var errBody = await res.Content.ReadAsStringAsync();
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine($"[{DateTime.Now:hh:mm:ss tt}] [Cloud Notice] {(int)res.StatusCode}: {errBody}");
            Console.ResetColor();
            return false;
        }
        catch (Exception ex)
        {
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine($"[{DateTime.Now:hh:mm:ss tt}] [Cloud Sync Warning] {ex.Message}");
            Console.ResetColor();
            return false;
        }
    }

    private static void LoadSyncedCache()
    {
        try
        {
            if (File.Exists(CacheFile))
            {
                var list = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(CacheFile));
                if (list != null)
                {
                    _syncedKeys = new HashSet<string>(list, StringComparer.OrdinalIgnoreCase);
                }
            }
        }
        catch { }
    }

    private static void SaveSyncedCache()
    {
        try
        {
            var recent = _syncedKeys.TakeLast(10000).ToList();
            File.WriteAllText(CacheFile, JsonSerializer.Serialize(recent));
        }
        catch { }
    }
}
