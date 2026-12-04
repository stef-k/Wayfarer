using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Wayfarer.Models;

namespace Wayfarer.Migrations;

/// <summary>Stable saved entity incarnations and separate gallery and cover uses.</summary>
[DbContext(typeof(ApplicationDbContext))]
[Migration("20261203123000_PlanningPhotos")]
public sealed class PlanningPhotos : Migration
{
    /// <summary>Keeps photo state out of structural DTOs, portability and ordinary URL processing.</summary>
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE public."Trips" ADD COLUMN "PhotoCoverVersion" uuid NOT NULL DEFAULT gen_random_uuid();
        ALTER TABLE public."Regions" ADD COLUMN "PhotoInstanceId" uuid NOT NULL DEFAULT gen_random_uuid(),
            ADD COLUMN "PhotoCoverVersion" uuid NOT NULL DEFAULT gen_random_uuid();
        ALTER TABLE public."Places" ADD COLUMN "PhotoInstanceId" uuid NOT NULL DEFAULT gen_random_uuid(),
            ADD COLUMN "PhotoPinVersion" uuid NOT NULL DEFAULT gen_random_uuid();
        ALTER TABLE public."Areas" ADD COLUMN "PhotoInstanceId" uuid NOT NULL DEFAULT gen_random_uuid();

        CREATE TABLE public.planning_photo_uses (
            kind text NOT NULL CHECK (kind IN ('region', 'place', 'area', 'trip-cover', 'region-cover')),
            target_id uuid NOT NULL,
            instance_id uuid NOT NULL,
            revision uuid NOT NULL,
            photos jsonb NOT NULL,
            PRIMARY KEY (kind, target_id),
            CHECK (kind NOT LIKE '%-cover' OR jsonb_array_length(photos) < 2)
        );

        CREATE VIEW public.planning_photo_targets AS
            SELECT 'region'::text AS kind, r."Id" AS id, r."PhotoInstanceId" AS instance,
                r."TripId" AS trip_id, r."UserId" AS owner, r."Name" AS name,
                NULL::double precision AS latitude, NULL::double precision AS longitude,
                NULL::uuid AS pin_version, NULL::text AS cover_url, NULL::uuid AS cover_version
            FROM public."Regions" r WHERE r."Name" <> 'Unassigned Places'
            UNION ALL
            SELECT 'region-cover', r."Id", r."PhotoInstanceId", r."TripId", r."UserId", r."Name",
                NULL, NULL, NULL, r."CoverImageUrl", r."PhotoCoverVersion"
            FROM public."Regions" r WHERE r."Name" <> 'Unassigned Places'
            UNION ALL
            SELECT 'place', p."Id", p."PhotoInstanceId", r."TripId", p."UserId", p."Name",
                ST_Y(p."Location"::geometry), ST_X(p."Location"::geometry), p."PhotoPinVersion", NULL, NULL
            FROM public."Places" p JOIN public."Regions" r ON p."RegionId" = r."Id" AND p."UserId" = r."UserId"
            UNION ALL
            SELECT 'area', a."Id", a."PhotoInstanceId", r."TripId", r."UserId", a."Name",
                NULL, NULL, NULL, NULL, NULL
            FROM public."Areas" a JOIN public."Regions" r ON a."RegionId" = r."Id"
            UNION ALL
            SELECT 'trip-cover', t."Id", t."TripInstanceId", t."Id", t."UserId", t."Name",
                NULL, NULL, NULL, t."CoverImageUrl", t."PhotoCoverVersion"
            FROM public."Trips" t;

        CREATE FUNCTION public.advance_photo_pin_version() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            NEW."PhotoPinVersion" = gen_random_uuid();
            RETURN NEW;
        END $$;
        CREATE TRIGGER advance_photo_pin_version BEFORE UPDATE OF "Location" ON public."Places"
            FOR EACH ROW WHEN (OLD."Location" IS DISTINCT FROM NEW."Location")
            EXECUTE FUNCTION public.advance_photo_pin_version();

        CREATE FUNCTION public.guard_planning_photo_loss() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            IF EXISTS (
                SELECT 1 FROM public.planning_photo_uses
                WHERE kind = ANY(TG_ARGV) AND target_id = OLD."Id" AND jsonb_array_length(photos) > 0
            ) OR (TG_TABLE_NAME = 'Trips' AND EXISTS (
                SELECT 1 FROM public.trip_photo_galleries
                WHERE trip_id = OLD."Id" AND jsonb_array_length(photos) > 0
            )) THEN
                RAISE EXCEPTION USING ERRCODE = 'P0493',
                    MESSAGE = 'Review this action in Wayfarer Web';
            END IF;
            DELETE FROM public.planning_photo_uses WHERE kind = ANY(TG_ARGV) AND target_id = OLD."Id";
            RETURN OLD;
        END $$;
        CREATE TRIGGER guard_trip_photo_loss BEFORE DELETE ON public."Trips"
            FOR EACH ROW EXECUTE FUNCTION public.guard_planning_photo_loss('trip-cover');
        CREATE TRIGGER guard_region_photo_loss BEFORE DELETE ON public."Regions"
            FOR EACH ROW EXECUTE FUNCTION public.guard_planning_photo_loss('region', 'region-cover');
        CREATE TRIGGER guard_place_photo_loss BEFORE DELETE ON public."Places"
            FOR EACH ROW EXECUTE FUNCTION public.guard_planning_photo_loss('place');
        CREATE TRIGGER guard_area_photo_loss BEFORE DELETE ON public."Areas"
            FOR EACH ROW EXECUTE FUNCTION public.guard_planning_photo_loss('area');

        CREATE FUNCTION public.guard_authored_photo_cover() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            NEW."PhotoCoverVersion" = gen_random_uuid();
            IF NEW."CoverImageUrl" IS NOT NULL AND EXISTS (SELECT 1 FROM public.planning_photo_uses WHERE kind = TG_ARGV[0]
                AND target_id = OLD."Id" AND jsonb_array_length(photos) > 0) THEN
                RAISE EXCEPTION USING ERRCODE = 'P0493',
                    MESSAGE = 'Review this action in Wayfarer Web';
            END IF;
            RETURN NEW;
        END $$;
        CREATE TRIGGER guard_trip_authored_cover BEFORE UPDATE OF "CoverImageUrl" ON public."Trips"
            FOR EACH ROW WHEN (NEW."CoverImageUrl" IS DISTINCT FROM OLD."CoverImageUrl")
            EXECUTE FUNCTION public.guard_authored_photo_cover('trip-cover');
        CREATE TRIGGER guard_region_authored_cover BEFORE UPDATE OF "CoverImageUrl" ON public."Regions"
            FOR EACH ROW WHEN (NEW."CoverImageUrl" IS DISTINCT FROM OLD."CoverImageUrl")
            EXECUTE FUNCTION public.guard_authored_photo_cover('region-cover');
        """);

    /// <summary>Retires Slice 2 media state without modifying authored URLs or Slice 1 records.</summary>
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TRIGGER guard_region_authored_cover ON public."Regions";
        DROP TRIGGER guard_trip_authored_cover ON public."Trips";
        DROP FUNCTION public.guard_authored_photo_cover();
        DROP TRIGGER guard_area_photo_loss ON public."Areas";
        DROP TRIGGER guard_place_photo_loss ON public."Places";
        DROP TRIGGER guard_region_photo_loss ON public."Regions";
        DROP TRIGGER guard_trip_photo_loss ON public."Trips";
        DROP FUNCTION public.guard_planning_photo_loss();
        DROP TRIGGER advance_photo_pin_version ON public."Places";
        DROP FUNCTION public.advance_photo_pin_version();
        DROP VIEW public.planning_photo_targets;
        DROP TABLE public.planning_photo_uses;
        ALTER TABLE public."Areas" DROP COLUMN "PhotoInstanceId";
        ALTER TABLE public."Places" DROP COLUMN "PhotoInstanceId", DROP COLUMN "PhotoPinVersion";
        ALTER TABLE public."Regions" DROP COLUMN "PhotoInstanceId", DROP COLUMN "PhotoCoverVersion";
        ALTER TABLE public."Trips" DROP COLUMN "PhotoCoverVersion";
        """);
}
