using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Homey.Data.Migrations;

/// <inheritdoc />
public partial class _20261210174924_AddRelists : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_changeevent_kind",
            table: "change_event");

        migrationBuilder.AddColumn<DateOnly>(
            name: "ended_on",
            table: "source_listing",
            type: "date",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "relist_dismissal",
            columns: table => new
            {
                id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                low_property_id = table.Column<int>(type: "integer", nullable: false),
                high_property_id = table.Column<int>(type: "integer", nullable: false),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_relist_dismissal", x => x.id);
                table.CheckConstraint("ck_relist_dismissal_order", "low_property_id < high_property_id");
                table.ForeignKey(
                    name: "fk_relist_dismissal_property_high_property_id",
                    column: x => x.high_property_id,
                    principalTable: "property",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_relist_dismissal_property_low_property_id",
                    column: x => x.low_property_id,
                    principalTable: "property",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.AddCheckConstraint(
            name: "ck_changeevent_kind",
            table: "change_event",
            sql: "kind in ('new_listing','price_change','back_on_market','availability_change','favorited','unfavorited','relisted')");

        migrationBuilder.CreateIndex(
            name: "ix_relist_dismissal_high_property_id",
            table: "relist_dismissal",
            column: "high_property_id");

        migrationBuilder.CreateIndex(
            name: "ix_relist_dismissal_low_property_id_high_property_id",
            table: "relist_dismissal",
            columns: new[] { "low_property_id", "high_property_id" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "relist_dismissal");

        migrationBuilder.DropCheckConstraint(
            name: "ck_changeevent_kind",
            table: "change_event");

        migrationBuilder.DropColumn(
            name: "ended_on",
            table: "source_listing");

        migrationBuilder.AddCheckConstraint(
            name: "ck_changeevent_kind",
            table: "change_event",
            sql: "kind in ('new_listing','price_change','back_on_market','availability_change','favorited','unfavorited')");
    }
}
