using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Homey.Data.Migrations;

/// <inheritdoc />
public partial class _20261212150356_AddRelistCheckedAt : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "relist_checked_at",
            table: "property",
            type: "timestamp with time zone",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "relist_checked_at",
            table: "property");
    }
}
