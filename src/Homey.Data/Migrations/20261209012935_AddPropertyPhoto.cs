using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Homey.Data.Migrations;

/// <inheritdoc />
public partial class _20261209012935_AddPropertyPhoto : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "property_photo",
            columns: table => new
            {
                property_id = table.Column<int>(type: "integer", nullable: false),
                media_key = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                content_type = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                bytes = table.Column<byte[]>(type: "bytea", nullable: false),
                fetched_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_property_photo", x => x.property_id);
                table.ForeignKey(
                    name: "fk_property_photo_property_property_id",
                    column: x => x.property_id,
                    principalTable: "property",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "property_photo");
    }
}
