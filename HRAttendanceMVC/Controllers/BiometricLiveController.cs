using System.Security.Claims;
using HRAttendanceMVC.Domain.Helpers;
using HRAttendanceMVC.Services.Biometric;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HRAttendanceMVC.Controllers;

[Authorize(Roles = "HR,Admin")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class BiometricLiveController : Controller
{
    private readonly BiometricLiveService _biometricService;
    private readonly IServiceProvider _serviceProvider;

    public BiometricLiveController(BiometricLiveService biometricService, IServiceProvider serviceProvider)
    {
        _biometricService = biometricService;
        _serviceProvider = serviceProvider;
    }

    private int CurrentOrgId
    {
        get
        {
            var orgId = PermissionConstants.GetOrganizationScopeId(User);
            if (orgId.HasValue && orgId.Value > 0) return orgId.Value;
            return int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var uid) && uid > 0 ? uid : 1;
        }
    }

    private int CurrentHttpPort => HttpContext?.Connection.LocalPort is > 0 ? HttpContext.Connection.LocalPort : 5000;

    [HttpGet("/BiometricLive")]
    [HttpGet("/BiometricLive/Index")]
    public IActionResult Index()
    {
        return View();
    }

    [HttpGet("/api/biometric-live/dashboard")]
    public async Task<IActionResult> Dashboard([FromQuery] int force = 0)
    {
        var payload = await _biometricService.BuildDashboardPayloadAsync(
            CurrentOrgId,
            force == 1,
            CurrentHttpPort,
            _serviceProvider);
        return Ok(payload);
    }

    [HttpPost("/api/biometric-live/sync")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Sync()
    {
        var payload = await _biometricService.SyncOrgMachinesAsync(
            CurrentOrgId,
            CurrentHttpPort,
            _serviceProvider);
        return Ok(payload);
    }

    [HttpGet("/api/biometric-live/machines")]
    public IActionResult GetMachines()
    {
        var machines = _biometricService.GetMachines(CurrentOrgId);
        return Ok(new { ok = true, machines });
    }

    [HttpPost("/api/biometric-live/machines")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveMachine([FromBody] BiometricMachineRequest req)
    {
        if (req == null)
            return BadRequest(new { ok = false, error = "Invalid machine payload" });

        var res = await _biometricService.SaveOrUpdateMachineAsync(CurrentOrgId, req, _serviceProvider);
        if (!res.Ok)
            return BadRequest(new { ok = false, error = res.Error });

        return Ok(new
        {
            ok = true,
            connected = res.Connected,
            waiting = res.Waiting,
            message = res.Message,
            machine = res.Machine
        });
    }

    [HttpPost("/api/biometric-live/machines/toggle")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleMachine([FromBody] BiometricToggleRequest req)
    {
        if (req == null || string.IsNullOrWhiteSpace(req.Id))
            return BadRequest(new { ok = false, error = "Machine id is required" });

        var machine = await _biometricService.ToggleMachineAsync(CurrentOrgId, req.Id, req.Enabled);
        if (machine == null)
            return NotFound(new { ok = false, error = "Machine not found" });

        return Ok(new { ok = true, machine });
    }

    [HttpDelete("/api/biometric-live/machines")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteMachine([FromQuery] string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return BadRequest(new { ok = false, error = "Machine id is required" });

        await _biometricService.DeleteMachineAsync(CurrentOrgId, id);
        return Ok(new { ok = true });
    }

    [HttpPost("/api/biometric-live/machines/test")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> TestMachine([FromBody] BiometricPullRequest req)
    {
        var res = await _biometricService.TestMachineConnectionAsync(CurrentOrgId, req?.Id, req?.Ip, req?.Port);
        if (!res.Ok && string.IsNullOrWhiteSpace(req?.Ip))
            return BadRequest(new { ok = false, message = res.Message, error = res.Message });

        return Ok(new { ok = res.Ok, message = res.Message, latencyMs = res.LatencyMs });
    }

    [HttpPost("/api/biometric-live/machines/pull")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> PullMachine([FromBody] BiometricPullRequest req)
    {
        if (req == null || string.IsNullOrWhiteSpace(req.Ip))
            return BadRequest(new { ok = false, error = "Machine IP required" });

        var res = await _biometricService.PullMachineNowAsync(CurrentOrgId, req, _serviceProvider);
        return Ok(new
        {
            ok = res.Ok,
            added = res.Added,
            totalOnDevice = res.TotalOnDevice,
            deviceTime = res.DeviceTime,
            error = res.Error
        });
    }

    [HttpGet("/api/biometric-live/detect-local")]
    public async Task<IActionResult> DetectLocal()
    {
        var res = await _biometricService.DetectLocalMdbAsync(CurrentOrgId);
        return Ok(res);
    }

    [HttpPost("/api/biometric-live/scan-network")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ScanNetwork(CancellationToken ct)
    {
        var found = await _biometricService.ScanNetworkAsync(ct);
        return Ok(new { ok = true, found });
    }

    [HttpPost("/api/biometric-live/settings")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateSettings([FromBody] BiometricSettingsRequest req)
    {
        var settings = await _biometricService.UpdateSettingsAsync(CurrentOrgId, req ?? new BiometricSettingsRequest());
        return Ok(new { ok = true, settings });
    }
}
