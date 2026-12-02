using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Wayfarer.Models;

namespace Wayfarer.Migrations;

/// <summary>Account selection periods and durable automatic-effect suppression for filtered captures.</summary>
[DbContext(typeof(ApplicationDbContext))]
[Migration("20261202120000_ActiveTrip")]
public sealed class ActiveTrip : Migration
{
    /// <summary>Root loss advances the revision in the deleting transaction, including replacement imports.</summary>
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE public.active_trip_selections (
            subject_id text PRIMARY KEY REFERENCES public."AspNetUsers" ("Id") ON DELETE CASCADE,
            revision uuid NOT NULL DEFAULT gen_random_uuid(),
            started_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            trip_id uuid, instance_id uuid,
            CHECK ((trip_id IS NULL) = (instance_id IS NULL))
        );
        CREATE TABLE public.automatic_visit_keys (
            subject_id text REFERENCES public."AspNetUsers" ("Id") ON DELETE CASCADE,
            capture_key uuid NOT NULL,
            PRIMARY KEY (subject_id, capture_key)
        );
        CREATE FUNCTION public.clear_lost_active_trip() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            UPDATE public.active_trip_selections SET trip_id = NULL, instance_id = NULL,
                revision = gen_random_uuid(), started_at = clock_timestamp()
            WHERE subject_id = OLD."UserId" AND trip_id = OLD."Id" AND instance_id = OLD."TripInstanceId";
            RETURN NULL;
        END $$;
        CREATE TRIGGER active_trip_deleted AFTER DELETE ON public."Trips"
            FOR EACH ROW EXECUTE FUNCTION public.clear_lost_active_trip();
        CREATE TRIGGER active_trip_replaced AFTER UPDATE OF "Id", "TripInstanceId", "UserId" ON public."Trips"
            FOR EACH ROW WHEN ((OLD."Id", OLD."TripInstanceId", OLD."UserId") IS DISTINCT FROM
                (NEW."Id", NEW."TripInstanceId", NEW."UserId")) EXECUTE FUNCTION public.clear_lost_active_trip();
        """);

    /// <summary>Removes the selection callbacks before removing their backing tables.</summary>
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TRIGGER active_trip_replaced ON public."Trips";
        DROP TRIGGER active_trip_deleted ON public."Trips";
        DROP FUNCTION public.clear_lost_active_trip();
        DROP TABLE public.automatic_visit_keys, public.active_trip_selections;
        """);
}
