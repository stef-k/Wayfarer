using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Wayfarer.Models;

namespace Wayfarer.Migrations;

/// <summary>Persists new provider duration evidence while leaving every legacy active estimate intact.</summary>
[DbContext(typeof(ApplicationDbContext))]
[Migration("20261129120000_SegmentProviderDurationBasis")]
public sealed class SegmentProviderDurationBasis : Migration
{
    /// <summary>Introduces the optional bound total and private retained capture slots without backfilling guesses.</summary>
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE public."Segments"
            ADD COLUMN "ProviderAutomaticTicks" bigint,
            ADD COLUMN "ProviderRouteDigest" varchar(71),
            ADD CONSTRAINT "CK_Segments_ProviderDurationBasis" CHECK (
                ("ProviderAutomaticTicks" IS NULL AND "ProviderRouteDigest" IS NULL) OR
                ("ProviderAutomaticTicks" IS NOT NULL AND "ProviderRouteDigest" IS NOT NULL AND
                    "ProviderAutomaticTicks" >= 0 AND "ProviderAutomaticTicks" % 10 = 0 AND
                    "ProviderRouteDigest" ~ '^sha256:[0-9a-f]{64}$'));
        ALTER TABLE public."TripCompositions"
            ADD COLUMN "ProviderDurationA" jsonb,
            ADD COLUMN "ProviderDurationB" jsonb,
            ADD CONSTRAINT "CK_TripComposition_ProviderDurationLifetime" CHECK (
                "FinishedAt" IS NULL OR ("ProviderDurationA" IS NULL AND "ProviderDurationB" IS NULL));
        """);

    /// <summary>Removes only the basis and its retained private evidence.</summary>
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE public."TripCompositions" DROP COLUMN "ProviderDurationA", DROP COLUMN "ProviderDurationB";
        ALTER TABLE public."Segments" DROP COLUMN "ProviderAutomaticTicks", DROP COLUMN "ProviderRouteDigest";
        """);
}
