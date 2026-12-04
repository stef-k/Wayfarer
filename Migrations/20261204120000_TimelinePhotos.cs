using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Wayfarer.Models;

namespace Wayfarer.Migrations;

/// <summary>Isolates Web Timeline photo state from Location interchange and existing Trip uses.</summary>
[DbContext(typeof(ApplicationDbContext))]
[Migration("20261204120000_TimelinePhotos")]
public sealed class TimelinePhotos : Migration
{
    /// <summary>Tracks record lifetimes and retires publication at the persistence boundary on every write path.</summary>
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE public."Locations"
            ADD COLUMN "TimelinePhotoLifetime" uuid NOT NULL DEFAULT gen_random_uuid(),
            ADD COLUMN "TimelinePhotoPositionVersion" uuid NOT NULL DEFAULT gen_random_uuid();

        CREATE TABLE public.timeline_photo_settings (
            owner text PRIMARY KEY REFERENCES public."AspNetUsers" ("Id") ON DELETE CASCADE,
            revision uuid NOT NULL,
            enabled boolean NOT NULL,
            metres integer NOT NULL CHECK (metres BETWEEN 50 AND 5000),
            minutes integer NOT NULL CHECK (minutes BETWEEN 1 AND 120)
        );
        CREATE TABLE public.timeline_photo_placements (
            owner text REFERENCES public."AspNetUsers" ("Id") ON DELETE CASCADE,
            connection uuid,
            asset uuid,
            revision uuid NOT NULL,
            location integer REFERENCES public."Locations" ("Id"),
            digest text,
            label text,
            public_id uuid UNIQUE,
            verified jsonb,
            PRIMARY KEY (owner, connection, asset),
            CHECK ((location IS NULL) = (digest IS NULL) AND (location IS NULL) = (label IS NULL)),
            CHECK ((public_id IS NULL) = (verified IS NULL) AND (location IS NOT NULL OR public_id IS NULL))
        );
        CREATE INDEX ix_timeline_photo_placements_location ON public.timeline_photo_placements (location);
        CREATE TABLE public.timeline_photo_dismissals (
            location integer REFERENCES public."Locations" ("Id") ON DELETE CASCADE,
            connection uuid,
            asset uuid,
            revision uuid NOT NULL,
            PRIMARY KEY (location, connection, asset)
        );

        CREATE TABLE public.timeline_photo_receipts (
            owner text REFERENCES public."AspNetUsers" ("Id") ON DELETE CASCADE,
            operation uuid,
            retain_until timestamptz NOT NULL,
            correlation text NOT NULL,
            outcome jsonb NOT NULL,
            PRIMARY KEY (owner, operation)
        );
        CREATE INDEX ix_timeline_photo_receipts_retention ON public.timeline_photo_receipts (owner, retain_until);

        CREATE FUNCTION public.retire_timeline_location_photos() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            IF TG_OP = 'DELETE' OR OLD."UserId" IS DISTINCT FROM NEW."UserId" THEN
                UPDATE public.timeline_photo_placements SET location = NULL, digest = NULL, label = NULL,
                    public_id = NULL, verified = NULL, revision = gen_random_uuid()
                    WHERE location = OLD."Id";
                DELETE FROM public.timeline_photo_dismissals WHERE location = OLD."Id";
                IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
                NEW."TimelinePhotoLifetime" = gen_random_uuid();
            ELSIF OLD."LocalTimestamp" IS DISTINCT FROM NEW."LocalTimestamp"
                OR ST_AsEWKB(OLD."Coordinates"::geometry) IS DISTINCT FROM ST_AsEWKB(NEW."Coordinates"::geometry) THEN
                UPDATE public.timeline_photo_placements SET public_id = NULL, verified = NULL, revision = gen_random_uuid()
                    WHERE location = OLD."Id";
            END IF;
            IF OLD."UserId" IS DISTINCT FROM NEW."UserId"
                OR OLD."LocalTimestamp" IS DISTINCT FROM NEW."LocalTimestamp"
                OR ST_AsEWKB(OLD."Coordinates"::geometry) IS DISTINCT FROM ST_AsEWKB(NEW."Coordinates"::geometry)
                OR OLD."TimeZoneId" IS DISTINCT FROM NEW."TimeZoneId"
                OR OLD."OriginalLocalTimestamp" IS DISTINCT FROM NEW."OriginalLocalTimestamp"
                OR OLD."OriginalUtcOffsetSeconds" IS DISTINCT FROM NEW."OriginalUtcOffsetSeconds"
                OR OLD."OriginalTimeZoneId" IS DISTINCT FROM NEW."OriginalTimeZoneId" THEN
                NEW."TimelinePhotoPositionVersion" = gen_random_uuid();
            END IF;
            RETURN NEW;
        END $$;
        CREATE TRIGGER retire_timeline_location_photos BEFORE UPDATE OR DELETE ON public."Locations"
            FOR EACH ROW EXECUTE FUNCTION public.retire_timeline_location_photos();
        """);

    /// <summary>Discards Timeline photo choices only. Existing records, Trip uses and Immich originals are unchanged.</summary>
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TRIGGER retire_timeline_location_photos ON public."Locations";
        DROP FUNCTION public.retire_timeline_location_photos();
        DROP TABLE public.timeline_photo_receipts, public.timeline_photo_dismissals, public.timeline_photo_placements, public.timeline_photo_settings;
        ALTER TABLE public."Locations" DROP COLUMN "TimelinePhotoLifetime", DROP COLUMN "TimelinePhotoPositionVersion";
        """);
}
