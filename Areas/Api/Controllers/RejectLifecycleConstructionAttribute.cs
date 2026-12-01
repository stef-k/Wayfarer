using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Filters;
using Wayfarer.Services;
using Wayfarer.Services.TripMetadataReceipts;

namespace Wayfarer.Areas.Api.Controllers;

/// <summary>Prevents a misdirected protected construction or close from reaching an older unmarked bearer writer.</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class RejectLifecycleConstructionAttribute : Attribute, IAsyncResourceFilter
{
    /// <summary>Rejects protected dispatch before model binding can ignore the marker or body.</summary>
    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        var request = context.HttpContext.Request;
        try
        {
            if (request.Headers.ContainsKey(TripMetadataIdentity.ProofHeader) || await IsMarkedAsync(request))
            {
                context.Result = TripLifecycleWire.Invalid().ToActionResult();
                return;
            }
        }
        catch (TripMetadataMutationRejected refusal)
        {
            context.Result = refusal.ToActionResult();
            return;
        }
        await next();
    }

    /// <summary>Leaves unmarked body bytes intact for the existing action input formatter.</summary>
    private static async Task<bool> IsMarkedAsync(HttpRequest request)
    {
        if (!request.HasJsonContentType()) return false;
        request.EnableBuffering();
        try
        {
            var body = await TripLifecycleWire.ReadBytesAsync(request.Body, TripLifecycleWire.ConstructionLimit,
                request.HttpContext.RequestAborted);
            using var json = JsonDocument.Parse(body);
            return json.RootElement.ValueKind == JsonValueKind.Object
                && json.RootElement.EnumerateObject().Any(property =>
                    property.Name.Equals("receiptContract", StringComparison.OrdinalIgnoreCase));
        }
        catch (JsonException) { return false; }
        finally { request.Body.Position = 0; }
    }
}
