using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Homey.Data.Migrations;

/// <inheritdoc />
public partial class _20261208052302_AddDigest : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "digest_run_id",
            table: "change_event",
            type: "integer",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "digest_run",
            columns: table => new
            {
                id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                channel = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                status = table.Column<string>(type: "text", nullable: false),
                item_count = table.Column<int>(type: "integer", nullable: false),
                urgent_count = table.Column<int>(type: "integer", nullable: false),
                error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_digest_run", x => x.id);
                table.CheckConstraint("ck_digestrun_status", "status in ('sent','failed')");
            });

        migrationBuilder.CreateIndex(
            name: "ix_change_event_digest_run_id",
            table: "change_event",
            column: "digest_run_id");

        migrationBuilder.CreateIndex(
            name: "ix_digest_run_created_at",
            table: "digest_run",
            column: "created_at");

        migrationBuilder.AddForeignKey(
            name: "fk_change_event_digest_runs_digest_run_id",
            table: "change_event",
            column: "digest_run_id",
            principalTable: "digest_run",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "fk_change_event_digest_runs_digest_run_id",
            table: "change_event");

        migrationBuilder.DropTable(
            name: "digest_run");

        migrationBuilder.DropIndex(
            name: "ix_change_event_digest_run_id",
            table: "change_event");

        migrationBuilder.DropColumn(
            name: "digest_run_id",
            table: "change_event");
    }
}
