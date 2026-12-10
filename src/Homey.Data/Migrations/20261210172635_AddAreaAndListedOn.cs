using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Homey.Data.Migrations;

/// <inheritdoc />
public partial class _20261210172635_AddAreaAndListedOn : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateOnly>(
            name: "listed_on",
            table: "source_listing",
            type: "date",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "subdivision",
            table: "property",
            type: "character varying(120)",
            maxLength: 120,
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "listed_on",
            table: "source_listing");

        migrationBuilder.DropColumn(
            name: "subdivision",
            table: "property");
    }
}
