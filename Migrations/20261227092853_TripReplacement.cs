using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wayfarer.Migrations
{
    /// <inheritdoc />
    public partial class TripReplacement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // A constant avoids rewriting existing Trips. Their full comparison includes ID and lifetime.
            migrationBuilder.AddColumn<Guid>(
                name: "ReplacementId",
                schema: "public",
                table: "Trips",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("44ea5756-6833-4ccc-9fbe-bf74852b0624"));

            // Switch future inserts to independent values while the migration still holds the table lock.
            migrationBuilder.Sql("""ALTER TABLE public."Trips" ALTER COLUMN "ReplacementId" SET DEFAULT gen_random_uuid();""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ReplacementId",
                schema: "public",
                table: "Trips");
        }
    }
}
