using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Torii.Api.Exceptions;
using Torii.Api.Services.Auditing;
using Torii.Api.Services.Tenancy;

namespace Torii.Api.Controllers;

[ApiController]
public class ToriController : ControllerBase
{
    /// <summary>
    /// Id of the signed-in user, read from the JWT (sub claim).
    /// Only use on <c>[Authorize]</c> actions.
    /// </summary>
    protected long CurrentUserId
    {
        get
        {
            var id = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
            return long.TryParse(id, out var userId)
                ? userId
                : throw new AuthenticationException("User could not be identified.");
        }
    }

    /// <summary>
    /// Tenant context of the request, resolved from the <c>{tenant}</c> route value by
    /// <see cref="TenantContextFilter"/> (no tenant on global routes).
    /// </summary>
    protected ITenantContext CurrentTenant => HttpContext.RequestServices.GetRequiredService<ITenantContext>();

    /// <summary>Writes audit entries without data trace (downloads, exports), see <see cref="AuditWriter"/>.</summary>
    protected AuditWriter AuditLog => HttpContext.RequestServices.GetRequiredService<AuditWriter>();
}
