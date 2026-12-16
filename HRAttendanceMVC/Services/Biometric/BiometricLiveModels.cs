using System.Text.Json.Serialization;

namespace HRAttendanceMVC.Services.Biometric;

public sealed class BiometricMachineConfig
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Location { get; set; } = "Main Office";
    public string Brand { get; set; } = "Realtime";
    public string Model { get; set; } = "RS9w";
    public string SerialNo { get; set; } = "";
    public string Mode { get; set; } = "auto";
    public string Ip { get; set; } = "";
    public int Port { get; set; } = 5005;
    public string Token { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string Notes { get; set; } = "";
    public string LastStatus { get; set; } = "Waiting for Machine Data";
    public string LastSeen { get; set; } = "";
    public int PunchCount { get; set; }
    public string? LastPunch { get; set; }
    public string ResyncToken { get; set; } = "";
}

public sealed class BiometricStoredPunch
{
    public string Id { get; set; } = "";
    public string MachineId { get; set; } = "";
    public string CardNo { get; set; } = "";
    public string RawUserId { get; set; } = "";
    public string UserName { get; set; } = "";
    public string PunchTime { get; set; } = "";
    public string Inout { get; set; } = "IN";
    public string SerialNo { get; set; } = "";
    public string MachineName { get; set; } = "";
    public string Location { get; set; } = "";
    public string Source { get; set; } = "Direct Machine";
    public bool SyncedToAttendance { get; set; }
}

public sealed class BiometricDeviceUser
{
    public string UserId { get; set; } = "";
    public string CardNo { get; set; } = "";
    public string Name { get; set; } = "";
}

public sealed class BiometricSettings
{
    public int PushPort { get; set; } = 8100;
    public string MdbPath { get; set; } = @"C:\Program Files (x86)\Attendance Management System\AttendanceTracker11.9\attendance_db.mdb";
}

public sealed class BiometricEmployeeView
{
    [JsonPropertyName("Empid")]
    public string Empid { get; set; } = "";

    [JsonPropertyName("EmpName")]
    public string EmpName { get; set; } = "";

    [JsonPropertyName("EmpCode")]
    public string EmpCode { get; set; } = "";

    [JsonPropertyName("SerialNumber")]
    public string SerialNumber { get; set; } = "";

    [JsonPropertyName("CardNo")]
    public string CardNo { get; set; } = "";

    [JsonPropertyName("Dept_Names")]
    public string Dept_Names { get; set; } = "-";

    [JsonPropertyName("Desig_names")]
    public string Desig_names { get; set; } = "-";
}

public sealed class BiometricPunchView
{
    public string Id { get; set; } = "";
    public string MachineId { get; set; } = "";
    public string CardNo { get; set; } = "";
    public string ShortId { get; set; } = "";
    public string EmpName { get; set; } = "";
    public string Department { get; set; } = "-";
    public string Designation { get; set; } = "-";
    public string PunchTime { get; set; } = "";
    public string Inout { get; set; } = "IN";
    public string SerialNo { get; set; } = "-";
    public string MachineName { get; set; } = "";
    public string Location { get; set; } = "";
    public string Source { get; set; } = "";
}

public sealed class BiometricPacketLog
{
    public string Time { get; set; } = "";
    public string Source { get; set; } = "";
    public string Detail { get; set; } = "";
    public string Preview { get; set; } = "";
}

public sealed class BiometricPendingDevice
{
    public string SerialNo { get; set; } = "";
    public string RemoteIp { get; set; } = "";
    public string Protocol { get; set; } = "Push";
    public string LastSeen { get; set; } = "";
}

public sealed class BiometricLocalIpInfo
{
    public string Interface { get; set; } = "";
    public string Address { get; set; } = "";
}

public sealed class BiometricServerInfo
{
    public int HttpPort { get; set; }
    public int PushPort { get; set; } = 8100;
    public bool PushListenerActive { get; set; }
    public string? PushListenerError { get; set; }
    public List<BiometricLocalIpInfo> LocalIPs { get; set; } = new();
}

public sealed class BiometricDashboardPayload
{
    public bool Ok { get; set; } = true;
    public bool RequireSetup { get; set; }
    public string ServerTime { get; set; } = "";
    public string? SyncedAt { get; set; }
    public bool DbAvailable { get; set; }
    public string? DbError { get; set; }
    public bool LocalWindowsHost { get; set; }
    public BiometricServerInfo ServerInfo { get; set; } = new();
    public List<BiometricEmployeeView> Employees { get; set; } = new();
    public List<BiometricMachineConfig> Machines { get; set; } = new();
    public List<BiometricPunchView> Punches { get; set; } = new();
    public List<BiometricPacketLog> PacketLogs { get; set; } = new();
    public List<BiometricPendingDevice> PendingDevices { get; set; } = new();
    public string? SyncNote { get; set; }
}

public sealed class BiometricMachineRequest
{
    public string? Id { get; set; }
    public string? Name { get; set; }
    public string? Location { get; set; }
    public string? Brand { get; set; }
    public string? Model { get; set; }
    public string? SerialNo { get; set; }
    public string? Mode { get; set; }
    public string? Ip { get; set; }
    public int? Port { get; set; }
    public string? Notes { get; set; }
}

public sealed class BiometricPullRequest
{
    public string? Id { get; set; }
    public string? Ip { get; set; }
    public int? Port { get; set; }
    public string? SerialNo { get; set; }
}

public sealed class BiometricToggleRequest
{
    public string Id { get; set; } = "";
    public bool Enabled { get; set; }
}

public sealed class BiometricSettingsRequest
{
    public string? MdbPath { get; set; }
}

public sealed class BiometricIncomingPunch
{
    public string UserId { get; set; } = "";
    public string CardNo { get; set; } = "";
    public string UserName { get; set; } = "";
    public string PunchTime { get; set; } = "";
    public string Inout { get; set; } = "IN";
    public string SerialNo { get; set; } = "";
    public string Token { get; set; } = "";
    public string RemoteIp { get; set; } = "";
    public string Source { get; set; } = "Direct Machine";
}

public sealed class BiometricVerifyResult
{
    public bool Connected { get; set; }
    public bool Waiting { get; set; }
    public bool FromBridgeOrPush { get; set; }
    public string Status { get; set; } = "";
    public string Message { get; set; } = "";
}

public sealed class BiometricBridgeMachineItem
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

public sealed class BiometricBridgeUserDto
{
    public string UserId { get; set; } = "";
    public string CardNo { get; set; } = "";
    public string Name { get; set; } = "";
}

public sealed class BiometricBridgePunchDto
{
    public string UserId { get; set; } = "";
    public string CardNo { get; set; } = "";
    public string UserName { get; set; } = "";
    public string PunchTime { get; set; } = "";
    public string Inout { get; set; } = "IN";
}

public sealed class BiometricBridgeSyncRequest
{
    public int OrgId { get; set; }
    public string? MachineId { get; set; }
    public string? SerialNo { get; set; }
    public bool Connected { get; set; }
    public string? StatusMessage { get; set; }
    public string? DeviceTime { get; set; }
    public List<BiometricBridgeUserDto>? Users { get; set; }
    public List<BiometricBridgePunchDto>? Punches { get; set; }
}
