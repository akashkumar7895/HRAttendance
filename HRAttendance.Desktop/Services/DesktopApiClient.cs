using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using HRAttendance.Desktop.Models;

namespace HRAttendance.Desktop.Services;

public sealed class DesktopApiClient
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private HttpClient _http;
    private string _baseUrl;

    public DesktopApiClient(string baseUrl)
    {
        _baseUrl = NormalizeBaseUrl(baseUrl);
        _http = new HttpClient
        {
            BaseAddress = new Uri(_baseUrl),
            Timeout = TimeSpan.FromSeconds(15)
        };
    }

    public string BaseUrl => _baseUrl;

    public void UpdateBaseUrl(string baseUrl)
    {
        var normalized = NormalizeBaseUrl(baseUrl);
        if (string.Equals(normalized, _baseUrl, StringComparison.OrdinalIgnoreCase)) return;

        var existingAuth = _http.DefaultRequestHeaders.Authorization;
        _baseUrl = normalized;
        var next = new HttpClient
        {
            BaseAddress = new Uri(_baseUrl),
            Timeout = TimeSpan.FromSeconds(15)
        };
        if (existingAuth != null)
            next.DefaultRequestHeaders.Authorization = existingAuth;
        _http.Dispose();
        _http = next;
    }

    public void SetToken(string? token)
    {
        _http.DefaultRequestHeaders.Authorization = string.IsNullOrWhiteSpace(token)
            ? null
            : new AuthenticationHeaderValue("Bearer", token);
    }

    private static string NormalizeBaseUrl(string url)
    {
        var cleaned = (url ?? "http://localhost:5150").Trim().TrimEnd('/');
        if (!cleaned.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            && !cleaned.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            cleaned = "http://" + cleaned;
        }
        return cleaned + "/";
    }

    public async Task<(bool Ok, string Error, DesktopLoginResponse? Data)> LoginAsync(DesktopLoginRequest req, CancellationToken ct = default)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync("api/desktop/auth/login", req, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
            {
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.TryGetProperty("message", out var msg))
                        return (false, msg.GetString() ?? "Login failed.", null);
                }
                catch { }
                return (false, $"Login failed ({(int)resp.StatusCode}).", null);
            }

            var data = JsonSerializer.Deserialize<DesktopLoginResponse>(body, JsonOpts);
            if (data == null || !data.Success)
                return (false, data?.Message ?? "Login failed.", null);

            SetToken(data.Token);
            return (true, string.Empty, data);
        }
        catch (Exception ex)
        {
            return (false, $"Cannot connect to API ({_baseUrl}): {ex.Message}", null);
        }
    }

    public async Task<bool> LogoutAsync(DesktopLogoutRequest req, CancellationToken ct = default)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync("api/desktop/auth/logout", req, ct);
            SetToken(null);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            SetToken(null);
            return false;
        }
    }

    public async Task<(bool Ok, DesktopSyncBatchResponse? Data)> SyncBatchAsync(DesktopSyncBatchRequest req, CancellationToken ct = default)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync("api/desktop/activity/sync", req, ct);
            if (!resp.IsSuccessStatusCode) return (false, null);
            var data = await resp.Content.ReadFromJsonAsync<DesktopSyncBatchResponse>(JsonOpts, ct);
            return (data != null && data.Success, data);
        }
        catch
        {
            return (false, null);
        }
    }

    public async Task<DesktopWorkSummaryDto?> GetTodaySummaryAsync(CancellationToken ct = default)
    {
        try
        {
            var resp = await _http.GetAsync("api/desktop/activity/today", ct);
            if (!resp.IsSuccessStatusCode) return null;
            return await resp.Content.ReadFromJsonAsync<DesktopWorkSummaryDto>(JsonOpts, ct);
        }
        catch
        {
            return null;
        }
    }

    public async Task<List<DesktopWorkSummaryDto>> GetHistoryAsync(DateTime fromDate, DateTime toDate, CancellationToken ct = default)
    {
        try
        {
            var url = $"api/desktop/activity/history?fromDate={fromDate:yyyy-MM-dd}&toDate={toDate:yyyy-MM-dd}";
            var resp = await _http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return new List<DesktopWorkSummaryDto>();
            var data = await resp.Content.ReadFromJsonAsync<DesktopHistoryResponse>(JsonOpts, ct);
            return data?.Items ?? new List<DesktopWorkSummaryDto>();
        }
        catch
        {
            return new List<DesktopWorkSummaryDto>();
        }
    }
}
