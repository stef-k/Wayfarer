using Wayfarer.Services.VisitPhotos;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Wayfarer.Models;
using Wayfarer.Services.TimelinePhotos;
using Wayfarer.Services.TripPhotos;
using static Wayfarer.Services.TripPhotos.MobilePhotoProtocol;

namespace Wayfarer.Areas.Api.Controllers;

/// <summary>Read-only owner photos. Every operation authenticates the bearer independently of Identity cookies.</summary>
[Area("Api"), Route("api/mobile/photos/v1"), AllowAnonymous]
public sealed class MobilePhotosController(ApplicationDbContext db) : ControllerBase
{
    private const int ListLimit = 16 * 1024;
    private static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };
    private MobileTripPhotos Photos => HttpContext.RequestServices.GetRequiredService<MobileTripPhotos>();

    private MobileTimelinePhotos Timeline => HttpContext.RequestServices.GetRequiredService<MobileTimelinePhotos>();

    private MobileVisitPhotos Visits => HttpContext.RequestServices.GetRequiredService<MobileVisitPhotos>();

    /// <summary>Reports only completely implemented owner domains.</summary>
    [HttpGet]
    public Task<IActionResult> Capability() =>
        RunAsync(HttpContext, db, 5, async (subjectId, ct) =>
        {
            var policy = await HttpContext.RequestServices.GetRequiredService<PhotoOutboundPolicy>().ReadAsync(ct);
            return new JsonResult(new { contract = Contract, subjectId, domains = new[] { "trip", "location", "visit" },
                enabled = policy.Options.Enabled });
        });

    /// <summary>Read one exact saved target without sending identifiers in the URL or contacting the provider.</summary>
    [HttpPost("list")]
    public Task<IActionResult> List() => RunAsync(HttpContext, db, 5, ListAsync);

    /// <summary>Bound even chunked requests before parsing the closed JSON shape.</summary>
    private async Task<IActionResult> ListAsync(string subject, CancellationToken ct)
    {
        if (!MediaTypeHeaderValue.TryParse(Request.ContentType, out var type) ||
            !string.Equals(type.MediaType, "application/json", StringComparison.OrdinalIgnoreCase) ||
            type.CharSet != null && !string.Equals(type.CharSet.Trim('"'), "utf-8", StringComparison.OrdinalIgnoreCase))
            return Error(415, "unsupported_media_type");
        if (Request.ContentLength > ListLimit) return Error(413, "request_too_large");
        var bytes = new byte[ListLimit + 1];
        var length = await Request.Body.ReadAtLeastAsync(bytes, bytes.Length, false, ct);
        if (length > ListLimit) return Error(413, "request_too_large");
        Task<IActionResult>? task;
        try { task = Dispatch(bytes.AsSpan(0, length), subject, ct); }
        catch (JsonException) { return Error(400, "invalid_request"); }
        return task == null ? Error(400, "invalid_request") : await task;
    }

    /// <summary>Parse the closed target shape before dispatch. Only a Location or Visit supports a cursor.</summary>
    private Task<IActionResult>? Dispatch(ReadOnlySpan<byte> body, string subject, CancellationToken ct)
    {
        var query = JsonSerializer.Deserialize<ListQuery>(body, Strict);
        if (query == null || query.SubjectId.Length is 0 or > 4096 || query.Target.ValueKind != JsonValueKind.Object)
            return null;
        // Typed decoding reports malformed Unicode escapes through the JSON error boundary.
        if (query.Target.TryGetProperty("kind", out var kind) && kind.ValueKind == JsonValueKind.String &&
            kind.Deserialize<string>(Strict) is string domain && domain is "location" or "visit")
        {
            string? cursor = null;
            if (query.Cursor.ValueKind != JsonValueKind.Undefined)
            {
                if (query.Cursor.ValueKind != JsonValueKind.String ||
                    query.Cursor.Deserialize<string>(Strict) is not { Length: > 0 and <= 4096 } value ||
                    value.Any(c => c is <= ' ' or > '~')) return null;
                cursor = value;
            }
            if (domain == "visit")
            {
                var visit = query.Target.Deserialize<MobilePlacementTarget<Guid>>(Strict);
                return visit == null || visit.Id == Guid.Empty ? null : Read(Visits, visit);
            }
            var location = query.Target.Deserialize<MobilePlacementTarget<int>>(Strict);
            return location == null || location.Id <= 0 ? null : Read(Timeline, location);

            // Validate both generations before disclosing a subject mismatch.
            Task<IActionResult>? Read<T>(MobilePlacementPhotos<T> service, MobilePlacementTarget<T> parent)
            {
                if (parent.Instance == Guid.Empty || parent.Version == Guid.Empty) return null;
                return query.SubjectId == subject ? service.ListAsync(subject, parent, cursor, ct)
                    : Task.FromResult<IActionResult>(Error(404, "target_unavailable"));
            }
        }
        var target = query.Target.Deserialize<MobilePhotoTarget>(Strict);
        if (target == null || query.Cursor.ValueKind != JsonValueKind.Undefined) return null;
        if (target.Id == Guid.Empty || target.Instance == Guid.Empty || target.TripId == Guid.Empty ||
            target.TripInstance == Guid.Empty || target.Kind.Length == 0) return null;
        if (query.SubjectId != subject || target.Scope is { IsValid: false } ||
            target.Kind is "trip" or "trip-cover" && (target.Id != target.TripId || target.Instance != target.TripInstance))
            return Task.FromResult<IActionResult>(Error(404, "target_unavailable"));
        return Photos.ListAsync(subject, target, ct);
    }

    /// <summary>Ignore conditional headers and ranges. Only an explicit detail check can omit the JPEG.</summary>
    [HttpGet("preview")]
    public Task<IActionResult> Preview() => RunAsync(HttpContext, db, 20, PreviewAsync, preview: true);

    /// <summary>Require one unambiguous representation and reference before provider work.</summary>
    private async Task<IActionResult> PreviewAsync(string subject, CancellationToken ct)
    {
        var headers = Request.Headers;
        var check = headers.ContainsKey(Check);
        if (headers["X-Wayfarer-Photo-Reference"] is not [string proof] || proof.Length is 0 or > 4096 ||
            proof.Any(c => c is ',' or <= ' ' or > '~') ||
            headers["X-Wayfarer-Photo-Size"] is not [string size] || size is not ("thumbnail" or "preview" or "detail") ||
            check && (headers[Check] is not ["1"] || size != "detail"))
            return Error(400, "invalid_request");
        return Photos.References.Open(proof) is { } trip
            ? await Photos.PreviewAsync(subject, trip, size, check, ct)
            : await Timeline.PreviewAsync(subject, proof, size, check, ct)
              ?? await Visits.PreviewAsync(subject, proof, size, check, ct)
              ?? Error(404, "target_unavailable");
    }

    /// <summary>Distinguish an omitted continuation from an explicit null.</summary>
    private sealed record ListQuery(string SubjectId, JsonElement Target, JsonElement Cursor = default);
}
