using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Homey.Data.Migrations;

/// <inheritdoc />
public partial class _20261208063252_MemberEmail : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "email",
            table: "member",
            type: "character varying(254)",
            maxLength: 254,
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "ix_member_email",
            table: "member",
            column: "email",
            unique: true);

        migrationBuilder.AddCheckConstraint(
            name: "ck_member_email_lowercase",
            table: "member",
            sql: "email is null or email = lower(email)");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "ix_member_email",
            table: "member");

        migrationBuilder.DropCheckConstraint(
            name: "ck_member_email_lowercase",
            table: "member");

        migrationBuilder.DropColumn(
            name: "email",
            table: "member");
    }
}
