using System.Security.Claims;
using Microsoft.AspNetCore.Mvc.Filters;
using Torii.Api.Exceptions;
using Torii.Api.Models;
using Torii.Api.Services.Auditing;

namespace Torii.Api.Services.Tenancy;

/// <summary>
/// Global filter resolving the tenant context of every action routed with a <c>{tenant}</c>
/// value (<c>/api/t/{tenant}/…</c>). A resource filter runs after the authorization filters, so
/// <c>[Authorize]</c> has already rejected anonymous calls.
/// </summary>
public sealed class TenantContextFilter(TenantContextResolver resolver) : IAsyncResourceFilter
{
    public const string RouteKey = "tenant";

    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        if (context.RouteData.Values.TryGetValue(RouteKey, out var value) && value is string slug)
        {
            var user = context.HttpContext.User;
            var id = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub");
            if (!long.TryParse(id, out var userId))
                throw new AuthenticationException("User could not be identified.");

            await resolver.ResolveAsync(slug, userId, context.HttpContext.RequestAborted);
        }

        await next();
    }
}

/// <summary>
/// The action needs <see cref="Feature"/> enabled for the tenant context: 403
/// <c>FEATURE_DISABLED</c> otherwise. Put it on every controller of a module.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
public sealed class RequireFeatureAttribute(Feature feature) : ActionFilterAttribute
{
    public Feature Feature { get; } = feature;

    public override async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var tenant = context.HttpContext.RequestServices.GetRequiredService<ITenantContext>();
        if (!tenant.HasFeature(Feature))
        {
            await AccessDenied.WriteAsync(context, new { feature = Feature.ToString() });
            throw new FeatureDisabledException(Feature);
        }
        await next();
    }
}

/// <summary>Records a refused tenant check in the audit log (R43, ACCESS_DENIED).</summary>
internal static class AccessDenied
{
    public static Task WriteAsync(ActionExecutingContext context, object details)
        => context.HttpContext.RequestServices.GetRequiredService<AuditWriter>()
            .WriteAsync(AuditAction.ACCESS_DENIED, details: details, ct: context.HttpContext.RequestAborted);
}

/// <summary>
/// The action needs one of <see cref="Roles"/> in the tenant context (super admins hold them
/// all, see <see cref="TenantContextResolver"/>): 403 otherwise.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
public sealed class RequireTenantRoleAttribute(params TenantRole[] roles) : ActionFilterAttribute
{
    public IReadOnlyList<TenantRole> Roles { get; } = roles;

    public override async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var tenant = context.HttpContext.RequestServices.GetRequiredService<ITenantContext>();
        if (!Roles.Any(tenant.HasRole))
        {
            await AccessDenied.WriteAsync(context, new { requiredRoles = Roles.Select(r => r.ToString()).ToList() });
            throw new ForbiddenException("You do not have the role needed for this action in this organization.");
        }
        await next();
    }
}

/// <summary>
/// The action is for staff members (or super admins) of the tenant: 404 otherwise, so a portal
/// user does not even learn that the resource exists.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class RequireStaffAttribute : ActionFilterAttribute
{
    public override void OnActionExecuting(ActionExecutingContext context)
    {
        var tenant = context.HttpContext.RequestServices.GetRequiredService<ITenantContext>();
        if (!tenant.IsStaff && !tenant.IsSuperAdmin)
            throw new NotFoundException("The requested resource was not found.");
    }
}
