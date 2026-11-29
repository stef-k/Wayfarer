using System.Text.Json.Serialization;
using System.ComponentModel.DataAnnotations;
using NetTopologySuite.Geometries;

namespace Wayfarer.Models;

/// <summary>Identifies automatic route-estimate versus explicit Manual duration intent, independently of route provenance.</summary>
public enum EstimatedDurationSource
{
    /// <summary>The accepted provider result or Wayfarer planner supplies the automatic estimate.</summary>
    Automatic = 0,

    /// <summary>The user explicitly supplies the duration.</summary>
    Manual = 1
}

/// <summary>
/// Represents a travel segment or leg between two places in a trip.
/// </summary>
public class Segment : Wayfarer.Models.Planning.IPlanningTarget
{
        /// <summary>Owner-private typed intentions; public/raw serialization and ordinary forms never include them.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        [Newtonsoft.Json.JsonIgnore]
        [Microsoft.AspNetCore.Mvc.ModelBinding.BindNever]
        [Microsoft.AspNetCore.Mvc.ModelBinding.Validation.ValidateNever]
        public Wayfarer.Models.Planning.PlanningAggregate? Planning { get; set; }

    /// <summary>PostgreSQL xmin value used only through opaque editor aggregate tokens.</summary>
    public uint RowVersion { get; set; }
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }

    /// <summary>User identifier from ASP.NET Identity.</summary>
    public string UserId { get; set; } = string.Empty;

    /// <summary>Foreign key to the parent trip.</summary>
    public Guid TripId { get; set; }

    /// <summary>Navigation property to the parent trip.</summary>
    [JsonIgnore]
    public Trip Trip { get; set; } = null!;

    /// <summary>Optional foreign key to the starting place.</summary>
    public Guid? FromPlaceId { get; set; }

    /// <summary>Navigation property to the starting place.</summary>
    [JsonIgnore]
    public Place? FromPlace { get; set; }

    /// <summary>Optional foreign key to the destination place.</summary>
    public Guid? ToPlaceId { get; set; }

    /// <summary>Navigation property to the destination place.</summary>
    [JsonIgnore]
    public Place? ToPlace { get; set; }

    /// <summary>Ordered intermediate saved-place anchors owned by this segment.</summary>
    [JsonIgnore]
    public ICollection<SegmentWaypoint> Waypoints { get; set; } = new List<SegmentWaypoint>();

    /// <summary>Optional authored title, independent of mode, route, Notes and private planning.</summary>
    [StringLength(200)]
    public string? Title { get; set; }

    /// <summary>Mode of transport (e.g., "walk", "bike").</summary>
    public string Mode { get; set; } = string.Empty;

    /// <summary>Optional catalog identity associated with the durable mode string.</summary>
    public Guid? TransportProfileId { get; set; }

    /// <summary>Catalog profile resolved for this segment without replacing its public mode string.</summary>
    [JsonIgnore]
    public TransportProfile? TransportProfile { get; set; }

    /// <summary>Geometry of the route as a LineString.</summary>
    public LineString? RouteGeometry { get; set; }

    /// <summary>The single active saved duration, including a Manual override when selected.</summary>
    public TimeSpan? EstimatedDuration { get; set; }

    /// <summary>Identifies whether the estimated duration is automatic or manual.</summary>
    public EstimatedDurationSource EstimatedDurationSource { get; set; } = EstimatedDurationSource.Automatic;

    /// <summary>Accepted provider aggregate duration in PostgreSQL-precision ticks, independent of active duration.</summary>
    public long? ProviderAutomaticTicks { get; set; }

    /// <summary>Receipt-framed digest of the exact saved route to which the provider total applies.</summary>
    public string? ProviderRouteDigest { get; set; }

    /// <summary>The accepted route's saved distance in kilometres; a different planning formula does not replace it.</summary>
    public double? EstimatedDistanceKm { get; set; }

    /// <summary>Bounded provider-neutral normalized route instructions.</summary>
    [MaxLength(65535)] public string? RouteInstructionsJson { get; set; }
    /// <summary>Safe provider identity for an explicitly accepted retained route.</summary>
    [MaxLength(24)] public string? RouteProvider { get; set; }
    /// <summary>Gets historical provider-configuration identity as nullable scalar provenance.</summary>
    public Guid? RouteProviderConfigurationId { get; set; }
    /// <summary>Configuration and mapping authority version used to generate the route.</summary>
    public int? RouteProviderConfigurationVersion { get; set; }
    /// <summary>Stable Wayfarer transport-profile identity used by the mapping.</summary>
    public Guid? RouteTransportProfileId { get; set; }
    /// <summary>Bounded exact provider-native mapping value retained for stale/offline matching.</summary>
    [MaxLength(80)] public string? RouteMappingMode { get; set; }
    /// <summary>UTC instant at which the accepted provider route was generated.</summary>
    public DateTimeOffset? RouteGeneratedAt { get; set; }
    /// <summary>Safe linked attribution contract for display with the route.</summary>
    [MaxLength(500)] public string? RouteAttribution { get; set; }
    /// <summary>Rights-authorized route storage marker.</summary>
    [MaxLength(16)] public string? RouteStorageMode { get; set; }

    /// <summary>Order for displaying segments in the UI.</summary>
    public int DisplayOrder { get; set; }

    /// <summary>Rich-text HTML notes about this travel leg.</summary>
    public string? Notes { get; set; }
}
