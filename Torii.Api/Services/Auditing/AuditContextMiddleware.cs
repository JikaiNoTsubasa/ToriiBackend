using System.Diagnostics;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Torii.Api.Models;

namespace Torii.Api.Services.Auditing;

/// <summary>
/// Fills the scoped <see cref="AuditContext"/> from the request (method, path, IP, user agent,
/// trace id) and its authenticated user (JWT claims). Placed after <c>UseAuthentication</c>.
/// </summary>
public sealed class AuditContextMiddleware(RequestDelegate next)
{
    private const int MaxUserAgentLength = 512;
    private const int MaxPathLength = 512;

    public Task InvokeAsync(HttpContext http, AuditContext audit)
    {
        var request = http.Request;
        var userAgent = request.Headers.UserAgent.ToString();
        audit.SetRequest(
            request.Method,
            Truncate($"{request.PathBase}{request.Path}", MaxPathLength),
            http.Connection.RemoteIpAddress?.ToString(),
            string.IsNullOrEmpty(userAgent) ? null : Truncate(userAgent, MaxUserAgentLength),
            Activity.Current?.Id ?? http.TraceIdentifier);

        var user = http.User;
        if (user.Identity?.IsAuthenticated == true)
        {
            var id = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue(JwtRegisteredClaimNames.Sub);
            audit.SetUser(
                long.TryParse(id, out var userId) ? userId : null,
                user.FindFirstValue(ClaimTypes.Name),
                user.FindFirstValue(ClaimTypes.Email) ?? user.FindFirstValue(JwtRegisteredClaimNames.Email),
                user.IsInRole(PlatformRoles.SuperAdmin));
        }
        else
        {
            audit.SetUser(null, null, null, false);
        }

        return next(http);
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}
