using Microsoft.AspNetCore.Mvc.Filters;
using Wayfarer.Middleware;

namespace Wayfarer.Areas.Api.Controllers;

/// <summary>Refuses the old Web writer after trusted deployment lifecycle cutover, including all its routing aliases.</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class RejectLegacyWebLifecycleAttribute : Attribute, IAsyncResourceFilter
{
    /// <summary>Refuses before model binding, parsing or domain dispatch can select the obsolete path.</summary>
    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        if (TripDispatchIngressMiddleware.IsLifecycleVerified(context.HttpContext))
        {
            context.Result = PlanningReceiptPath.UpgradeRequired(context.HttpContext.Response);
            return;
        }
        await next();
    }
}
