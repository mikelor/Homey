using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Homey.Data.Migrations;

/// <inheritdoc />
public partial class _20261209035343_AddNeedsReviewStage : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_stagehistory_to_stage",
            table: "stage_history");

        migrationBuilder.DropCheckConstraint(
            name: "ck_householdproperty_stage",
            table: "household_property");

        migrationBuilder.AddCheckConstraint(
            name: "ck_stagehistory_to_stage",
            table: "stage_history",
            sql: "to_stage in ('new_candidate','needs_review','passed','want_to_tour','toured_candidate','toured_discarded','want_to_offer','offered','under_contract','closed','lost')");

        migrationBuilder.AddCheckConstraint(
            name: "ck_householdproperty_stage",
            table: "household_property",
            sql: "stage in ('new_candidate','needs_review','passed','want_to_tour','toured_candidate','toured_discarded','want_to_offer','offered','under_contract','closed','lost')");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Rolling back: homes waiting in review go back to the inbox, so the older, stricter check still holds.
        migrationBuilder.Sql("update household_property set stage = 'new_candidate' where stage = 'needs_review'");
        migrationBuilder.Sql("update stage_history set to_stage = 'new_candidate' where to_stage = 'needs_review'");
        migrationBuilder.Sql("update stage_history set from_stage = 'new_candidate' where from_stage = 'needs_review'");

        migrationBuilder.DropCheckConstraint(
            name: "ck_stagehistory_to_stage",
            table: "stage_history");

        migrationBuilder.DropCheckConstraint(
            name: "ck_householdproperty_stage",
            table: "household_property");

        migrationBuilder.AddCheckConstraint(
            name: "ck_stagehistory_to_stage",
            table: "stage_history",
            sql: "to_stage in ('new_candidate','passed','want_to_tour','toured_candidate','toured_discarded','want_to_offer','offered','under_contract','closed','lost')");

        migrationBuilder.AddCheckConstraint(
            name: "ck_householdproperty_stage",
            table: "household_property",
            sql: "stage in ('new_candidate','passed','want_to_tour','toured_candidate','toured_discarded','want_to_offer','offered','under_contract','closed','lost')");
    }
}
