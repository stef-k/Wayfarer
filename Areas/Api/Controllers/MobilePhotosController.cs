using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Wayfarer.Models;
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

    /// <summary>Reports only completely implemented owner domains.</summary>
    [HttpGet]
    public Task<IActionResult> Capability() =>
        RunAsync(HttpContext, db, 5, (subject, ct) => Photos.CapabilityAsync(subject, ct));

    /// <summary>Read one exact Trip slot without sending identifiers in the URL or contacting the provider.</summary>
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
        ListQuery? query;
        try { query = JsonSerializer.Deserialize<ListQuery>(bytes.AsSpan(0, length), Strict); }
        catch (JsonException) { return Error(400, "invalid_request"); }
        if (query == null || query.SubjectId.Length is 0 or > 4096) return Error(400, "invalid_request");
        var target = query.Target;
        if (target.Id == Guid.Empty || target.Instance == Guid.Empty || target.TripId == Guid.Empty ||
            target.TripInstance == Guid.Empty || target.Kind.Length == 0) return Error(400, "invalid_request");
        if (query.SubjectId != subject || target.Scope is { IsValid: false } ||
            target.Kind is "trip" or "trip-cover" && (target.Id != target.TripId || target.Instance != target.TripInstance))
            return Error(404, "target_unavailable");
        return await Photos.ListAsync(subject, target, ct);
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
        return await Photos.PreviewAsync(subject, proof, size, check, ct);
    }

    /// <summary>Trip galleries fit a single page. Extra keys, including cursor, are invalid.</summary>
    private sealed record ListQuery(string SubjectId, MobilePhotoTarget Target);
}
