using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Wayfarer.Models;

namespace Wayfarer.Migrations;

/// <summary>Web-only journal choices and retirement at the PostgreSQL write boundary.</summary>
[DbContext(typeof(ApplicationDbContext))]
[Migration("20261204130000_VisitJournalPhotos")]
public sealed class VisitJournalPhotos : Migration
{
    /// <summary>Defaults to no publication and leaves unrelated media authorities untouched.</summary>
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE public."Trips" ADD COLUMN "ShowJournalPhotos" boolean NOT NULL DEFAULT false,
            ADD COLUMN "JournalActivated" boolean NOT NULL DEFAULT false,
            ADD COLUMN "JournalSwitchRevision" uuid NOT NULL DEFAULT gen_random_uuid();
        ALTER TABLE public."AspNetUsers" ADD COLUMN "JournalDelayRevision" uuid NOT NULL DEFAULT gen_random_uuid();
        ALTER TABLE public."PlaceVisitEvents" ADD COLUMN "JournalLifetime" uuid NOT NULL DEFAULT gen_random_uuid(),
            ADD COLUMN "JournalVersion" uuid NOT NULL DEFAULT gen_random_uuid(),
            ADD COLUMN "JournalTripInstance" uuid;

        UPDATE public."PlaceVisitEvents" v SET "JournalTripInstance" = t."TripInstanceId" FROM public."Trips" t
            WHERE t."Id" = v."TripIdSnapshot" AND t."UserId" = v."UserId";

        CREATE TABLE public.visit_photo_settings (
            owner text PRIMARY KEY REFERENCES public."AspNetUsers" ("Id") ON DELETE CASCADE,
            revision uuid NOT NULL, enabled boolean NOT NULL,
            metres integer NOT NULL CHECK (metres BETWEEN 50 AND 5000),
            minutes integer NOT NULL CHECK (minutes BETWEEN 1 AND 120)
        );
        CREATE TABLE public.visit_photo_placements (
            owner text REFERENCES public."AspNetUsers" ("Id") ON DELETE CASCADE,
            connection uuid, asset uuid, revision uuid NOT NULL,
            visit uuid REFERENCES public."PlaceVisitEvents" ("Id"),
            digest text, label text, keep_private boolean NOT NULL, public_id uuid UNIQUE,
            verified jsonb, delay_approval uuid, area_approval uuid, area_rules uuid NOT NULL,
            PRIMARY KEY (owner, connection, asset),
            CHECK ((visit IS NULL) = (digest IS NULL) AND (visit IS NULL) = (label IS NULL)),
            CHECK ((public_id IS NULL) = (verified IS NULL) AND (visit IS NOT NULL OR public_id IS NULL)),
            CHECK (verified IS NOT NULL OR (delay_approval IS NULL AND area_approval IS NULL))
        );
        CREATE INDEX ix_visit_photo_placements_visit ON public.visit_photo_placements (visit);
        CREATE TABLE public.visit_photo_dismissals (
            visit uuid REFERENCES public."PlaceVisitEvents" ("Id") ON DELETE CASCADE,
            connection uuid, asset uuid, revision uuid NOT NULL,
            PRIMARY KEY (visit, connection, asset)
        );
        CREATE TABLE public.visit_photo_receipts (
            owner text REFERENCES public."AspNetUsers" ("Id") ON DELETE CASCADE,
            operation uuid, retain_until timestamptz NOT NULL, correlation text NOT NULL, outcome jsonb NOT NULL,
            PRIMARY KEY (owner, operation)
        );
        CREATE INDEX ix_visit_photo_receipts_owner_retention ON public.visit_photo_receipts (owner, retain_until);

        CREATE FUNCTION public.visit_journal_switches() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            IF NOT NEW."IsPublic" THEN
                NEW."ShowJournalPhotos" = false;
                NEW."ShareProgressEnabled" = false;
            END IF;
            IF TG_OP = 'UPDATE' THEN
                IF (OLD."TripInstanceId", OLD."UserId") IS DISTINCT FROM (NEW."TripInstanceId", NEW."UserId") THEN
                    NEW."ShowJournalPhotos" = false;
                    NEW."JournalActivated" = false;
                END IF;
                IF (OLD."TripInstanceId", OLD."UserId", OLD."IsPublic", OLD."ShareProgressEnabled", OLD."ShowJournalPhotos")
                    IS DISTINCT FROM (NEW."TripInstanceId", NEW."UserId", NEW."IsPublic", NEW."ShareProgressEnabled", NEW."ShowJournalPhotos") THEN
                    NEW."JournalSwitchRevision" = gen_random_uuid();
                END IF;
            END IF;
            RETURN NEW;
        END $$;
        CREATE TRIGGER visit_journal_switches BEFORE INSERT OR UPDATE ON public."Trips"
            FOR EACH ROW EXECUTE FUNCTION public.visit_journal_switches();

        CREATE FUNCTION public.visit_journal_stop() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            IF TG_OP = 'INSERT' THEN
                SELECT t."TripInstanceId" INTO NEW."JournalTripInstance" FROM public."Trips" t
                    WHERE t."Id" = NEW."TripIdSnapshot" AND t."UserId" = NEW."UserId";
                RETURN NEW;
            END IF;
            IF TG_OP = 'DELETE' OR OLD."UserId" IS DISTINCT FROM NEW."UserId" THEN
                UPDATE public.visit_photo_placements SET visit = NULL, digest = NULL, label = NULL, keep_private = false,
                    public_id = NULL, verified = NULL, delay_approval = NULL, area_approval = NULL, revision = gen_random_uuid()
                    WHERE visit = OLD."Id";
                DELETE FROM public.visit_photo_dismissals WHERE visit = OLD."Id";
                IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
                NEW."JournalTripInstance" = NULL;
                NEW."JournalLifetime" = gen_random_uuid();
            END IF;
            IF (OLD."ArrivedAtUtc", OLD."EndedAtUtc", OLD."PlaceId", OLD."TripIdSnapshot",
                    ST_AsEWKB(OLD."PlaceLocationSnapshot"::geometry)) IS DISTINCT FROM
                (NEW."ArrivedAtUtc", NEW."EndedAtUtc", NEW."PlaceId", NEW."TripIdSnapshot",
                    ST_AsEWKB(NEW."PlaceLocationSnapshot"::geometry)) THEN
                UPDATE public.visit_photo_placements SET public_id = NULL, verified = NULL,
                    delay_approval = NULL, area_approval = NULL, keep_private = true, revision = gen_random_uuid()
                    WHERE visit = OLD."Id";
                NEW."JournalVersion" = gen_random_uuid();
            ELSIF (OLD."UserId", OLD."LastSeenAtUtc") IS DISTINCT FROM (NEW."UserId", NEW."LastSeenAtUtc") THEN
                NEW."JournalVersion" = gen_random_uuid();
            END IF;
            IF OLD."TripIdSnapshot" IS DISTINCT FROM NEW."TripIdSnapshot" THEN NEW."JournalTripInstance" = NULL; END IF;
            RETURN NEW;
        END $$;
        CREATE TRIGGER visit_journal_stop BEFORE INSERT OR UPDATE OR DELETE ON public."PlaceVisitEvents"
            FOR EACH ROW EXECUTE FUNCTION public.visit_journal_stop();

        CREATE FUNCTION public.visit_journal_delay() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            NEW."JournalDelayRevision" = gen_random_uuid();
            RETURN NEW;
        END $$;
        CREATE TRIGGER visit_journal_delay BEFORE UPDATE OF "PublicTimelineTimeThreshold" ON public."AspNetUsers"
            FOR EACH ROW WHEN (OLD."PublicTimelineTimeThreshold" IS DISTINCT FROM NEW."PublicTimelineTimeThreshold")
            EXECUTE FUNCTION public.visit_journal_delay();
        """ + AreaTriggers);

    // Invalidate only uses touched by the old or new polygon. The owner row serializes this
    // with exception approval and post-provider admission, including add/remove or edit/restore.
    private const string AreaTriggers = """
        CREATE FUNCTION public.visit_journal_area_changed(subject text, shape geometry) RETURNS void LANGUAGE sql AS $$
            UPDATE public.visit_photo_placements p SET area_rules = gen_random_uuid(), area_approval = NULL
            FROM public."PlaceVisitEvents" v
            WHERE p.owner = subject AND p.visit = v."Id" AND p.verified IS NOT NULL AND shape IS NOT NULL
              AND (ST_Contains(shape, v."PlaceLocationSnapshot"::geometry)
                OR ST_Contains(shape, ST_SetSRID(ST_MakePoint(
                    (p.verified->>'longitude')::float8, (p.verified->>'latitude')::float8), 4326)));
        $$;
        CREATE FUNCTION public.visit_journal_area() RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE prior_owner text; next_owner text; prior_shape geometry; next_shape geometry;
        BEGIN
            IF TG_OP <> 'INSERT' THEN prior_owner = OLD."UserId"; prior_shape = OLD."Area"::geometry; END IF;
            IF TG_OP <> 'DELETE' THEN next_owner = NEW."UserId"; next_shape = NEW."Area"::geometry; END IF;
            IF prior_owner IS DISTINCT FROM next_owner OR ST_AsEWKB(prior_shape) IS DISTINCT FROM ST_AsEWKB(next_shape) THEN
                PERFORM 1 FROM public."AspNetUsers" WHERE "Id" IN (prior_owner, next_owner) ORDER BY "Id" FOR NO KEY UPDATE;
                PERFORM public.visit_journal_area_changed(prior_owner, prior_shape);
                PERFORM public.visit_journal_area_changed(next_owner, next_shape);
            END IF;
            IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
            RETURN NEW;
        END $$;
        CREATE TRIGGER visit_journal_area BEFORE INSERT OR UPDATE OR DELETE ON public."HiddenAreas"
            FOR EACH ROW EXECUTE FUNCTION public.visit_journal_area();
        """;

    /// <summary>Discards Visit photo state and clears retired journal grants. Visits, Notes and other media survive.</summary>
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TRIGGER visit_journal_area ON public."HiddenAreas";
        DROP FUNCTION public.visit_journal_area(), public.visit_journal_area_changed(text, geometry);
        DROP TRIGGER visit_journal_delay ON public."AspNetUsers";
        DROP FUNCTION public.visit_journal_delay();
        DROP TRIGGER visit_journal_stop ON public."PlaceVisitEvents";
        DROP FUNCTION public.visit_journal_stop();
        DROP TRIGGER visit_journal_switches ON public."Trips";
        DROP FUNCTION public.visit_journal_switches();
        DROP TABLE public.visit_photo_receipts, public.visit_photo_dismissals, public.visit_photo_placements, public.visit_photo_settings;
        ALTER TABLE public."PlaceVisitEvents" DROP COLUMN "JournalLifetime", DROP COLUMN "JournalVersion", DROP COLUMN "JournalTripInstance";
        ALTER TABLE public."AspNetUsers" DROP COLUMN "JournalDelayRevision";
        ALTER TABLE public."Trips" DROP COLUMN "ShowJournalPhotos", DROP COLUMN "JournalActivated", DROP COLUMN "JournalSwitchRevision";
        """);
}
