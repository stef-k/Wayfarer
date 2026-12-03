using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Wayfarer.Models;

namespace Wayfarer.Migrations;

/// <summary>Owner Immich authority, lifetime-bound galleries and durable photo operation outcomes.</summary>
[DbContext(typeof(ApplicationDbContext))]
[Migration("20261203120000_TripPhotos")]
public sealed class TripPhotos : Migration
{
    /// <summary>Creates private tables outside export, copy, and native Trip graphs.</summary>
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE public.trip_photo_profiles (
            subject_id text PRIMARY KEY REFERENCES public."AspNetUsers" ("Id") ON DELETE CASCADE,
            revision uuid NOT NULL,
            connection_id uuid NOT NULL,
            endpoint text,
            account_id uuid NOT NULL,
            protected_key text,
            rules jsonb NOT NULL,
            CHECK ((endpoint IS NULL) = (protected_key IS NULL))
        );
        CREATE TABLE public.trip_photo_galleries (
            trip_id uuid PRIMARY KEY REFERENCES public."Trips" ("Id") ON DELETE CASCADE,
            instance_id uuid NOT NULL,
            subject_id text NOT NULL,
            revision uuid NOT NULL,
            photos jsonb NOT NULL
        );
        CREATE TABLE public.trip_photo_receipts (
            subject_id text REFERENCES public."AspNetUsers" ("Id") ON DELETE CASCADE,
            operation_id uuid,
            retain_until timestamptz NOT NULL,
            correlation text NOT NULL,
            outcome jsonb NOT NULL,
            PRIMARY KEY (subject_id, operation_id)
        );
        CREATE INDEX ix_trip_photo_receipts_retention ON public.trip_photo_receipts (subject_id, retain_until);
        CREATE FUNCTION public.clear_replaced_trip_photos() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            DELETE FROM public.trip_photo_galleries WHERE trip_id = OLD."Id";
            RETURN NULL;
        END $$;
        CREATE TRIGGER trip_photos_replaced AFTER UPDATE OF "TripInstanceId", "UserId" ON public."Trips"
            FOR EACH ROW WHEN ((OLD."TripInstanceId", OLD."UserId") IS DISTINCT FROM
                (NEW."TripInstanceId", NEW."UserId")) EXECUTE FUNCTION public.clear_replaced_trip_photos();
        """);

    /// <summary>Drops Slice 1 photo state without changing saved Trips.</summary>
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TRIGGER trip_photos_replaced ON public."Trips";
        DROP FUNCTION public.clear_replaced_trip_photos();
        DROP TABLE public.trip_photo_receipts, public.trip_photo_galleries, public.trip_photo_profiles;
        """);
}
