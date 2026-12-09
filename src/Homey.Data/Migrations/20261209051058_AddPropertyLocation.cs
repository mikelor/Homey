using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Homey.Data.Migrations;

/// <inheritdoc />
public partial class _20261209051058_AddPropertyLocation : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<double>(
            name: "latitude",
            table: "property",
            type: "double precision",
            nullable: true);

        migrationBuilder.AddColumn<double>(
            name: "longitude",
            table: "property",
            type: "double precision",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "latitude",
            table: "property");

        migrationBuilder.DropColumn(
            name: "longitude",
            table: "property");
    }
}
