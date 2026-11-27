using System.Diagnostics;
using System.Security.Claims;

namespace HRAttendanceMVC.Middleware;

public class RequestTimingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<RequestTimingMiddleware> _logger;

    public RequestTimingMiddleware(RequestDelegate next, ILogger<RequestTimingMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            await _next(context);
        }
        finally
        {
            sw.Stop();
            var role = context.User.FindFirst(ClaimTypes.Role)?.Value ?? "Anonymous";
            var path = context.Request.Path.Value ?? "/";

            if (sw.ElapsedMilliseconds > 500)
            {
                _logger.LogWarning(
                    "Slow HTTP {Method} {Path} responded {StatusCode} in {ElapsedMs}ms (Role: {Role})",
                    context.Request.Method, path, context.Response.StatusCode, sw.ElapsedMilliseconds, role);
            }
            else if (!path.StartsWith("/css/", StringComparison.OrdinalIgnoreCase)
                  && !path.StartsWith("/js/", StringComparison.OrdinalIgnoreCase)
                  && !path.StartsWith("/images/", StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogInformation(
                    "HTTP {Method} {Path} responded {StatusCode} in {ElapsedMs}ms (Role: {Role})",
                    context.Request.Method, path, context.Response.StatusCode, sw.ElapsedMilliseconds, role);
            }
        }
    }
}
