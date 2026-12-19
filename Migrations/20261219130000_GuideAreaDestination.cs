using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Wayfarer.Models;

namespace Wayfarer.Migrations;

/// <summary>Check the destination after all retained children have moved, regardless of EF write order.</summary>
[DbContext(typeof(ApplicationDbContext))]
[Migration("20261219130000_GuideAreaDestination")]
public sealed class GuideAreaDestination : Migration
{
    /// <summary>Also retire still-ineligible bindings on databases that already applied TripGuide.</summary>
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE FUNCTION public.retire_hidden_area(area_id uuid) RETURNS void LANGUAGE sql AS $$
            UPDATE public."Trips" t SET guide_revision = gen_random_uuid(),
                guide = jsonb_set(t.guide, '{items}', COALESCE((
                    SELECT jsonb_agg(item ORDER BY position)
                    FROM jsonb_array_elements(t.guide->'items') WITH ORDINALITY AS entries(item, position)
                    WHERE item->>'target' <> 'area/' || area_id), '[]'))
            FROM public."Areas" a JOIN public."Regions" r ON r."Id" = a."RegionId"
            WHERE a."Id" = area_id AND r."TripId" = t."Id" AND r."Name" = 'Unassigned Places'
              AND NOT EXISTS (SELECT FROM public."Places" WHERE "RegionId" = r."Id")
              AND t.guide->'items' @> jsonb_build_array(jsonb_build_object('target', 'area/' || area_id));
        $$;

        SELECT public.retire_hidden_area(a."Id")
        FROM public."Areas" a JOIN public."Regions" r ON r."Id" = a."RegionId"
        JOIN public."Trips" t ON r."TripId" = t."Id"
        WHERE r."Name" = 'Unassigned Places' AND t.guide IS NOT NULL;

        CREATE FUNCTION public.check_guide_area_destination() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            PERFORM public.retire_hidden_area(NEW."Id");
            RETURN NULL;
        END $$;
        CREATE CONSTRAINT TRIGGER guide_area_destination AFTER UPDATE OF "RegionId" ON public."Areas"
            DEFERRABLE INITIALLY DEFERRED FOR EACH ROW WHEN (OLD."RegionId" <> NEW."RegionId")
            EXECUTE FUNCTION public.check_guide_area_destination();
        """);

    /// <summary>Removing enforcement cannot recreate consent.</summary>
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TRIGGER guide_area_destination ON public."Areas";
        DROP FUNCTION public.check_guide_area_destination();
        DROP FUNCTION public.retire_hidden_area(uuid);
        """);
}
