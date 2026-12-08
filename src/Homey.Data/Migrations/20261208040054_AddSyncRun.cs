using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Homey.Data.Migrations;

/// <inheritdoc />
public partial class _20261208040054_AddSyncRun : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "detail_refreshed_at",
            table: "source_listing",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "sync_run",
            columns: table => new
            {
                id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                trigger = table.Column<string>(type: "text", nullable: false),
                started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                status = table.Column<string>(type: "text", nullable: false),
                homes_checked = table.Column<int>(type: "integer", nullable: false),
                homes_changed = table.Column<int>(type: "integer", nullable: false),
                events_written = table.Column<int>(type: "integer", nullable: false),
                warnings = table.Column<int>(type: "integer", nullable: false),
                error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_sync_run", x => x.id);
                table.CheckConstraint("ck_syncrun_status", "status in ('running','succeeded','failed','needs_new_link','blocked','schema_drift')");
                table.CheckConstraint("ck_syncrun_trigger", "trigger in ('daily','manual','cli')");
            });

        migrationBuilder.CreateIndex(
            name: "ix_sync_run_started_at",
            table: "sync_run",
            column: "started_at");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "sync_run");

        migrationBuilder.DropColumn(
            name: "detail_refreshed_at",
            table: "source_listing");
    }
}
