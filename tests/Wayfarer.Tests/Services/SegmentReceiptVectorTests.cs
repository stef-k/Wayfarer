using System.Text;
using NetTopologySuite.Geometries;
using Wayfarer.Models;
using Wayfarer.Services;
using Wayfarer.Services.TripMetadataReceipts;
using Xunit;

namespace Wayfarer.Tests.Services;

/// <summary>Keeps the public wire and storage fingerprints reproducible independently of Data Protection.</summary>
public sealed class SegmentReceiptVectorTests
{
    private const string Owner = "owner-a";
    private static readonly Guid TripId = Guid.Parse("12345678-1234-4234-8234-123456789abc");
    private static readonly Guid SegmentId = Guid.Parse("23456789-2345-4345-8345-23456789abcd");

    /// <summary>The same Save bytes with different consent headers have different exact reviewed digests.</summary>
    [Theory]
    [InlineData("clear-A", "sha256:6bee9c84079e27889cecd5c8247c8f8321f7ddbba467a7baf3cd5ac0231e61e6")]
    [InlineData("clear-B", "sha256:2e90f0c99bc9396c742893e2242923907a791751cad170f4fc3bc44451f46dfb")]
    public void SaveDigestMatchesPublishedVector(string header, string expected)
    {
        const string body = """
            {"receiptContract":"trip-segment-receipt-1","expected":{"anchors":[]},"value":{"contract":"segment-route-notes-1","originalRouteToken":"rt-A","fromPlaceId":null,"toPlaceId":null,"waypointPlaceIds":[],"waypointRouteVertexIndices":[],"mode":"walk","estimatedDistanceKm":null,"estimatedDurationMinutes":null,"estimatedDurationSource":"Automatic","route":null}}
            """;
        var identity = new TripMetadataIdentity(TripMetadataIdentity.SegmentVersion, Owner, "web", "segment-save",
            TripId, "", default, default) { Target = new("segment", SegmentId) };
        Assert.Equal(expected, identity.StructureDigest(Encoding.UTF8.GetBytes(body), header));
    }

    /// <summary>Binds the published point and line EWKB, nullable profile and microsecond provenance in order.</summary>
    [Fact]
    public void ProviderRouteDigestMatchesPublishedVector()
    {
        var region = new Region { Id = Guid.NewGuid(), TripId = TripId, UserId = Owner, Name = "Vector" };
        var from = new Place { Id = Guid.Parse("3456789a-3456-4456-8456-3456789abcde"),
            UserId = Owner, Region = region, RegionId = region.Id, Location = new Point(0, 0) { SRID = 4326 } };
        var to = new Place { Id = Guid.Parse("456789ab-4567-4567-8567-456789abcdef"),
            UserId = Owner, Region = region, RegionId = region.Id, Location = new Point(1, 2) { SRID = 4326 } };
        var segment = new Segment
        {
            Id = SegmentId, TripId = TripId, UserId = Owner, Mode = "walk",
            FromPlaceId = from.Id, FromPlace = from, ToPlaceId = to.Id, ToPlace = to,
            RouteGeometry = new LineString([new(0, 0), new(1, 2)]) { SRID = 4326 },
            RouteInstructionsJson = "[]", RouteProvider = "geoapify", RouteMappingMode = "walk",
            RouteGeneratedAt = new DateTimeOffset(2026, 10, 23, 10, 21, 20, TimeSpan.Zero).AddTicks(1234560),
            RouteStorageMode = "persistent"
        };
        SegmentProviderDuration.Assign(segment, SegmentProviderDuration.NormalizeTicks(12.1254329));
        Assert.Equal("sha256:77c4b9b1d51ce675e77f888a55da5432be2f6c7c0d1be529a47d592b65c1972c",
            SegmentReceiptEffects.GeometryDigest(segment.RouteGeometry));
        Assert.Equal("sha256:072010af471eaf88ef53865e20322a3073f2f810a0daa6278ce3cd11c362ec33", segment.ProviderRouteDigest);
        Assert.Equal(121254330, SegmentProviderDuration.QualifiedTicks(segment));
    }
}
