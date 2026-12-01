using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Wayfarer.Models;

namespace Wayfarer.Migrations;

/// <summary>Backfills a separate lifetime identity for each existing Trip and every future root insert.</summary>
[DbContext(typeof(ApplicationDbContext))]
[Migration("20261201120100_TripRootLifetime")]
public sealed class TripRootLifetime : Migration
{
    /// <summary>Each row gets a database-generated instance independent of the public Trip identifier.</summary>
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""ALTER TABLE public."Trips" ADD COLUMN "TripInstanceId" uuid NOT NULL DEFAULT gen_random_uuid();""");

    /// <summary>Removes the private confirmation column on schema rollback.</summary>
    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""ALTER TABLE public."Trips" DROP COLUMN "TripInstanceId";""");
}
