using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Wayfarer.Models;

namespace Wayfarer.Migrations;

/// <summary>Unmapped publication columns cannot be copied by graph writers or serialized with a Trip.</summary>
[DbContext(typeof(ApplicationDbContext))]
[Migration("20261219120000_TripGuide")]
public sealed class TripGuide : Migration
{
    /// <summary>Retire approvals in the deleting transaction, including bulk writes and reused keys.</summary>
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE public."Trips" ADD COLUMN guide jsonb, ADD COLUMN guide_revision uuid NOT NULL DEFAULT gen_random_uuid();

        CREATE FUNCTION public.hide_trip_guide() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            NEW.guide := NULL;
            NEW.guide_revision := gen_random_uuid();
            RETURN NEW;
        END $$;
        CREATE TRIGGER hide_trip_guide BEFORE UPDATE ON public."Trips"
            FOR EACH ROW WHEN ((OLD."IsPublic", OLD."TripInstanceId", OLD."UserId") IS DISTINCT FROM
                               (NEW."IsPublic", NEW."TripInstanceId", NEW."UserId"))
            EXECUTE FUNCTION public.hide_trip_guide();

        CREATE FUNCTION public.retire_guide_target() RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE
            root uuid;
            gone text[] := ARRAY[TG_ARGV[0] || '/' || OLD."Id"];
            shadow uuid;
        BEGIN
            IF TG_TABLE_NAME IN ('Places','Areas') THEN
                SELECT "TripId" INTO root FROM public."Regions" WHERE "Id" = OLD."RegionId";
                IF TG_TABLE_NAME = 'Places' THEN shadow := OLD."RegionId"; END IF;
                IF TG_OP = 'UPDATE' THEN
                    IF EXISTS (SELECT FROM public."Regions" WHERE "Id" = NEW."RegionId" AND "TripId" = root)
                    THEN gone := '{}'; END IF;
                END IF;
            ELSE
                root := OLD."TripId";
                IF TG_TABLE_NAME = 'Regions' THEN
                    IF TG_OP = 'UPDATE' AND NEW."TripId" = root THEN
                        gone := '{}';
                        shadow := OLD."Id";
                    ELSE
                        gone := gone || ARRAY(SELECT 'place/' || "Id" FROM public."Places" WHERE "RegionId" = OLD."Id");
                        gone := gone || ARRAY(SELECT 'area/' || "Id" FROM public."Areas" WHERE "RegionId" = OLD."Id");
                    END IF;
                END IF;
            END IF;
            IF shadow IS NOT NULL AND EXISTS (SELECT FROM public."Regions" WHERE "Id" = shadow AND "Name" = 'Unassigned Places')
                AND NOT EXISTS (SELECT FROM public."Places" WHERE "RegionId" = shadow) THEN
                gone := array_append(gone, 'region/' || shadow);
                gone := gone || ARRAY(SELECT 'area/' || "Id" FROM public."Areas" WHERE "RegionId" = shadow);
            END IF;
            IF cardinality(gone) > 0 THEN
                UPDATE public."Trips" SET guide_revision = gen_random_uuid(),
                    guide = jsonb_set(guide, '{items}', COALESCE((
                        SELECT jsonb_agg(item) FROM jsonb_array_elements(guide->'items') item
                        WHERE NOT (item->>'target' = ANY(gone))), '[]'))
                    WHERE "Id" = root AND "IsPublic";
            END IF;
            RETURN NULL;
        END $$;
        CREATE TRIGGER retire_place AFTER DELETE OR UPDATE OF "RegionId" ON public."Places"
            FOR EACH ROW EXECUTE FUNCTION public.retire_guide_target('place');
        CREATE TRIGGER retire_area AFTER DELETE OR UPDATE OF "RegionId" ON public."Areas"
            FOR EACH ROW EXECUTE FUNCTION public.retire_guide_target('area');
        CREATE TRIGGER retire_segment AFTER DELETE ON public."Segments"
            FOR EACH ROW EXECUTE FUNCTION public.retire_guide_target('segment');
        CREATE TRIGGER move_segment AFTER UPDATE ON public."Segments" FOR EACH ROW WHEN (OLD."TripId" <> NEW."TripId")
            EXECUTE FUNCTION public.retire_guide_target('segment');
        CREATE TRIGGER retire_region AFTER DELETE OR UPDATE OF "TripId", "Name" ON public."Regions"
            FOR EACH ROW EXECUTE FUNCTION public.retire_guide_target('region');
        """);

    /// <summary>Downgrade discards publication consent only.</summary>
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP FUNCTION public.retire_guide_target() CASCADE;
        DROP FUNCTION public.hide_trip_guide() CASCADE;
        ALTER TABLE public."Trips" DROP COLUMN guide, DROP COLUMN guide_revision;
        """);
}
