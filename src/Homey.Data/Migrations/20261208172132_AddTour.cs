using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Homey.Data.Migrations;

/// <inheritdoc />
public partial class _20261208172132_AddTour : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "tour",
            columns: table => new
            {
                id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                search_profile_id = table.Column<int>(type: "integer", nullable: false),
                property_id = table.Column<int>(type: "integer", nullable: false),
                status = table.Column<string>(type: "text", nullable: false),
                requested_by_member_id = table.Column<int>(type: "integer", nullable: true),
                requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                preferred_times = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                note_to_agent = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                scheduled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                agent_note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                declined_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                confirmed_by_member_id = table.Column<int>(type: "integer", nullable: true),
                outcome = table.Column<string>(type: "text", nullable: true),
                completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_tour", x => x.id);
                table.CheckConstraint("ck_tour_outcome", "outcome in ('undecided','candidate','discarded')");
                table.CheckConstraint("ck_tour_status", "status in ('requested','confirmed','declined','rescheduled','done','cancelled')");
                table.ForeignKey(
                    name: "fk_tour_member_confirmed_by_member_id",
                    column: x => x.confirmed_by_member_id,
                    principalTable: "member",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_tour_member_requested_by_member_id",
                    column: x => x.requested_by_member_id,
                    principalTable: "member",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_tour_property_property_id",
                    column: x => x.property_id,
                    principalTable: "property",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_tour_search_profile_search_profile_id",
                    column: x => x.search_profile_id,
                    principalTable: "search_profile",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_tour_confirmed_by_member_id",
            table: "tour",
            column: "confirmed_by_member_id");

        migrationBuilder.CreateIndex(
            name: "ix_tour_property_id",
            table: "tour",
            column: "property_id");

        migrationBuilder.CreateIndex(
            name: "ix_tour_requested_by_member_id",
            table: "tour",
            column: "requested_by_member_id");

        migrationBuilder.CreateIndex(
            name: "ix_tour_scheduled_at",
            table: "tour",
            column: "scheduled_at");

        migrationBuilder.CreateIndex(
            name: "ux_tour_one_open_per_home",
            table: "tour",
            columns: new[] { "search_profile_id", "property_id" },
            unique: true,
            filter: "status in ('requested','confirmed','declined','rescheduled')");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "tour");
    }
}
