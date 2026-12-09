using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Homey.Data.Migrations;

/// <inheritdoc />
public partial class _20261209060749_AddTourStopOrder : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "stop_order",
            table: "tour",
            type: "integer",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "stop_order",
            table: "tour");
    }
}
