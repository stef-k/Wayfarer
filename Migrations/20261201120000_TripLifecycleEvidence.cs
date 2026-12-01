using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Wayfarer.Models;

namespace Wayfarer.Migrations;

/// <summary>Extends receipt history with byte-preserving lifecycle effect pages.</summary>
[DbContext(typeof(ApplicationDbContext))]
[Migration("20261201120000_TripLifecycleEvidence")]
public sealed class TripLifecycleEvidence : Migration
{
    /// <summary>Retains pages under their receipt and account erasure boundary.</summary>
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE public.trip_lifecycle_effect_pages (
            subject_id text NOT NULL,
            operation_id uuid NOT NULL,
            page_number integer NOT NULL CHECK (page_number >= 0),
            body bytea NOT NULL,
            PRIMARY KEY (subject_id, operation_id, page_number),
            FOREIGN KEY (subject_id, operation_id)
                REFERENCES public.trip_metadata_receipts (subject_id, operation_id) ON DELETE CASCADE
        );
        """);

    /// <summary>Removes the pages before the primary receipt ledger can be reverted.</summary>
    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP TABLE public.trip_lifecycle_effect_pages;");
}
