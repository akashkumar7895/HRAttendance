using System.Security.Cryptography;
using System.Text;
using HRAttendanceMVC.Domain.Helpers;
using HRAttendanceMVC.Services.Biometric;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace HRAttendanceMVC.Controllers;

/// <summary>
/// Receives direct HTTP/ADMS/Cloud pushes from biometric hardware (eSSL, ZKTeco, Realtime).
/// Mirrors BiometricWeb/server.js push endpoints and enforces strict registered-machine validation.
/// </summary>
[AllowAnonymous]
[IgnoreAntiforgeryToken]
public class BiometricPushController : ControllerBase
{
    private readonly BiometricLiveService _biometricService;
    private readonly IServiceProvider _serviceProvider;
    private readonly IConfiguration? _configuration;

    public BiometricPushController(
        BiometricLiveService biometricService,
        IServiceProvider serviceProvider,
        IConfiguration? configuration = null)
    {
        _biometricService = biometricService;
        _serviceProvider = serviceProvider;
        _configuration = configuration;
    }

    private string RemoteIp => (HttpContext.Connection.RemoteIpAddress?.ToString() ?? "").Replace("::ffff:", "");

    private string HeaderToken =>
        Request.Headers["X-Device-Token"].FirstOrDefault()
        ?? Request.Query["token"].FirstOrDefault()
        ?? "";

    private async Task<string> ReadRawBodyAsync()
    {
        using var reader = new StreamReader(Request.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        return await reader.ReadToEndAsync();
    }

    // ADMS / ICLOCK handshake (GET) and punch upload (POST)
    [HttpGet("/iclock/cdata")]
    public async Task<IActionResult> AdmsHandshake([FromQuery(Name = "SN")] string? sn)
    {
        var serial = sn ?? "";
        var (orgId, authMachine) = await _biometricService.FindMachineAcrossAllOrgsAsync(serial, HeaderToken);
        if (authMachine == null)
        {
            _biometricService.RecordPendingDevice(serial, RemoteIp, "eSSL / ZKTeco ADMS");
            _biometricService.LogPacket("Blocked ADMS Handshake", $"Unregistered SN={(string.IsNullOrEmpty(serial) ? "empty" : serial)} from {RemoteIp}");
            return StatusCode(403, "ERROR: Device not registered in Machine Setup");
        }

        await _biometricService.MarkAdmsHeartbeatAsync(orgId, serial);
        _biometricService.LogPacket("ADMS Handshake", $"SN={serial} ({authMachine.Name}) from {RemoteIp}");

        var body = $"GET OPTION FROM: {serial}\r\nStamp=0\r\nOpStamp=0\r\nErrorDelay=30\r\nDelay=10\r\nTransTimes=00:00;14:05\r\nTransInterval=1\r\nTransFlag=TransData AttLog\tOpLog\r\nRealtime=1\r\nEncrypt=0\r\n";
        return Content(body, "text/plain", Encoding.UTF8);
    }

    [HttpPost("/iclock/cdata")]
    [EnableRateLimiting("biometric")]
    public async Task<IActionResult> AdmsUpload([FromQuery(Name = "SN")] string? sn, [FromQuery] string? table)
    {
        var serial = sn ?? "";
        var body = await ReadRawBodyAsync();
        var items = BiometricLiveService.ParseFlexiblePayload(body, serial, RemoteIp, "Remote ADMS Push", HeaderToken);

        var (orgId, authMachine) = await _biometricService.FindMachineAcrossAllOrgsAsync(
            items.FirstOrDefault()?.SerialNo ?? serial,
            items.FirstOrDefault()?.Token ?? HeaderToken);

        if (authMachine == null || orgId <= 0)
        {
            _biometricService.RecordPendingDevice(serial, RemoteIp, "Remote ADMS Push");
            _biometricService.LogPacket("Blocked ADMS Push", $"Unregistered SN={(string.IsNullOrEmpty(serial) ? "empty" : serial)} from {RemoteIp}", body);
            return StatusCode(403, "ERROR: Machine not registered");
        }

        var result = await _biometricService.SaveIncomingPunchesAsync(orgId, items, serial, HeaderToken, RemoteIp, _serviceProvider);
        if (result.Blocked > 0 && result.Added == 0)
            return StatusCode(403, "ERROR: Machine not registered");

        _biometricService.LogPacket("ADMS Push", $"SN={serial} table={table ?? "ATTLOG"} from {RemoteIp} (+{result.Added})", body);
        return Content($"OK: {result.Added}", "text/plain", Encoding.UTF8);
    }

    [HttpGet("/iclock/getrequest")]
    [HttpPost("/iclock/getrequest")]
    [HttpGet("/iclock/devicecmd")]
    [HttpPost("/iclock/devicecmd")]
    public IActionResult AdmsAck()
    {
        return Content("OK", "text/plain", Encoding.UTF8);
    }

    // Realtime Cloud HTTP push endpoints (/Standard, /Standard/...)
    [AcceptVerbs("GET", "POST")]
    [Route("/Standard")]
    [Route("/Standard/{**rest}")]
    [EnableRateLimiting("biometric")]
    public async Task<IActionResult> RealtimeStandardPush([FromQuery] string? sn)
    {
        var body = await ReadRawBodyAsync();
        var serial = sn ?? "";
        var items = BiometricLiveService.ParseFlexiblePayload(body, serial, RemoteIp, "Realtime Cloud Push", HeaderToken);

        var (orgId, authMachine) = await _biometricService.FindMachineAcrossAllOrgsAsync(
            items.FirstOrDefault()?.SerialNo ?? serial,
            items.FirstOrDefault()?.Token ?? HeaderToken);

        if (authMachine == null || orgId <= 0)
        {
            _biometricService.RecordPendingDevice(serial, RemoteIp, "Realtime Cloud Push");
            return StatusCode(403, new { ret = "error", result = false, error = "Machine not setup/authorized" });
        }

        var result = await _biometricService.SaveIncomingPunchesAsync(orgId, items, serial, HeaderToken, RemoteIp, _serviceProvider);
        if (result.Blocked > 0 && result.Added == 0)
            return StatusCode(403, new { ret = "error", result = false, error = "Machine not setup/authorized" });

        _biometricService.LogPacket("Realtime Cloud HTTP", $"{Request.Method} {Request.Path} from {RemoteIp} (+{result.Added})", body);
        return Ok(new { ret = "ok", result = true, added = result.Added });
    }

    // Direct JSON / ADMS HTTP push (/api/push)
    [HttpPost("/api/push")]
    [HttpPost("/api/biometric-live/push")]
    [EnableRateLimiting("biometric")]
    public async Task<IActionResult> DirectPush([FromQuery] string? sn)
    {
        var body = await ReadRawBodyAsync();
        var serial = sn ?? "";
        var items = BiometricLiveService.ParseFlexiblePayload(body, serial, RemoteIp, "Direct Machine Push", HeaderToken);

        var (orgId, authMachine) = await _biometricService.FindMachineAcrossAllOrgsAsync(
            items.FirstOrDefault()?.SerialNo ?? serial,
            items.FirstOrDefault()?.Token ?? HeaderToken);

        if (authMachine == null || orgId <= 0)
        {
            _biometricService.RecordPendingDevice(items.FirstOrDefault()?.SerialNo ?? serial, RemoteIp, "Direct Machine Push");
            return StatusCode(403, new { ok = false, error = "Machine not set up or disabled. Pehle Machine Setup me add karein." });
        }

        var result = await _biometricService.SaveIncomingPunchesAsync(orgId, items, serial, HeaderToken, RemoteIp, _serviceProvider);
        if (result.Blocked > 0 && result.Added == 0)
            return StatusCode(403, new { ok = false, error = "Machine not set up or disabled. Pehle Machine Setup me add karein." });

        _biometricService.LogPacket("HTTP Push API", $"POST {Request.Path} from {RemoteIp} (+{result.Added})", body);
        return Ok(new { ok = true, added = result.Added });
    }

    // Authenticated LAN Sync Bridge endpoints (used by office PC RealtimeSyncTool)
    [HttpGet("/api/biometric-live/bridge/machines")]
    public IActionResult BridgeGetMachines()
    {
        if (!IsValidBridgeKey(out var authError))
        {
            return Unauthorized(new { ok = false, error = authError });
        }

        var machines = _biometricService.GetBridgeMachines();
        return Ok(new
        {
            ok = true,
            serverTime = TimeHelper.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            machines
        });
    }

    [HttpPost("/api/biometric-live/bridge/sync")]
    [EnableRateLimiting("biometric")]
    public async Task<IActionResult> BridgeSync([FromBody] BiometricBridgeSyncRequest req)
    {
        if (!IsValidBridgeKey(out var authError))
        {
            return Unauthorized(new { ok = false, error = authError });
        }

        if (req == null)
        {
            return BadRequest(new { ok = false, error = "Invalid sync payload" });
        }

        var res = await _biometricService.ApplyBridgeSyncAsync(req, _serviceProvider);
        if (!res.Ok)
        {
            return NotFound(new { ok = false, error = res.Status });
        }

        return Ok(new { ok = true, added = res.Added, status = res.Status });
    }

    private bool IsValidBridgeKey(out string error)
    {
        var configuredKey = _configuration?["BiometricAuth:ApiKey"];
        if (string.IsNullOrWhiteSpace(configuredKey))
        {
            error = "Biometric API authentication is not configured on the server.";
            return false;
        }

        var providedKey = Request.Headers["X-Biometric-Key"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(providedKey))
        {
            error = "Missing X-Biometric-Key authentication header.";
            return false;
        }

        var expectedBytes = Encoding.UTF8.GetBytes(configuredKey);
        var actualBytes = Encoding.UTF8.GetBytes(providedKey);
        if (!CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes))
        {
            error = "Invalid biometric bridge key.";
            return false;
        }

        error = string.Empty;
        return true;
    }
}
