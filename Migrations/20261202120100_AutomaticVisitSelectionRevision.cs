using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Wayfarer.Models;

namespace Wayfarer.Migrations;

/// <summary>Persists the selection period that confirmed each new automatic visit.</summary>
[DbContext(typeof(ApplicationDbContext))]
[Migration("20261202120100_AutomaticVisitSelectionRevision")]
public sealed class AutomaticVisitSelectionRevision : Migration
{
    /// <summary>Leaves historical visits unmarked because their confirming period is unknown.</summary>
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.AddColumn<Guid>(
        name: "AutomaticSelectionRevision", table: "PlaceVisitEvents", type: "uuid", nullable: true);

    /// <summary>Removes the period marker without modifying the visit history.</summary>
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropColumn(
        name: "AutomaticSelectionRevision", table: "PlaceVisitEvents");
}
