using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Homey.Data.Migrations;

/// <inheritdoc />
public partial class _20261208070418_AddBackupRun : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "backup_run",
            columns: table => new
            {
                id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                status = table.Column<string>(type: "text", nullable: false),
                name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                bytes = table.Column<long>(type: "bigint", nullable: false),
                pruned = table.Column<int>(type: "integer", nullable: false),
                error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_backup_run", x => x.id);
                table.CheckConstraint("ck_backuprun_status", "status in ('succeeded','failed')");
            });

        migrationBuilder.CreateIndex(
            name: "ix_backup_run_started_at",
            table: "backup_run",
            column: "started_at");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "backup_run");
    }
}
