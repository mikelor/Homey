using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Homey.Data.Migrations;

/// <inheritdoc />
public partial class _20261208034834_InitialSchema : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "property",
            columns: table => new
            {
                id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                mls_number = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                street_number = table.Column<string>(type: "text", nullable: true),
                street_name = table.Column<string>(type: "text", nullable: true),
                unit_number = table.Column<string>(type: "text", nullable: true),
                city = table.Column<string>(type: "text", nullable: true),
                state = table.Column<string>(type: "text", nullable: true),
                postal_code = table.Column<string>(type: "text", nullable: true),
                beds = table.Column<decimal>(type: "numeric(4,1)", precision: 4, scale: 1, nullable: true),
                baths = table.Column<decimal>(type: "numeric(4,1)", precision: 4, scale: 1, nullable: true),
                square_feet = table.Column<int>(type: "integer", nullable: true),
                year_built = table.Column<int>(type: "integer", nullable: true),
                tax_annual_override = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: true),
                insurance_annual_override = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: true),
                hoa_none_confirmed = table.Column<bool>(type: "boolean", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_property", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "search_profile",
            columns: table => new
            {
                id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                cost_assumptions_json = table.Column<string>(type: "jsonb", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_search_profile", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "hoa_fee",
            columns: table => new
            {
                id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                property_id = table.Column<int>(type: "integer", nullable: false),
                name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                amount = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: false),
                frequency = table.Column<string>(type: "text", nullable: false),
                source = table.Column<string>(type: "text", nullable: false),
                is_mandatory = table.Column<bool>(type: "boolean", nullable: false),
                as_of = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                note = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_hoa_fee", x => x.id);
                table.CheckConstraint("ck_hoa_fee_amount", "amount >= 0");
                table.CheckConstraint("ck_hoafee_frequency", "frequency in ('monthly','quarterly','semiannual','annual','one_time')");
                table.CheckConstraint("ck_hoafee_source", "source in ('one_home','zillow','manual')");
                table.ForeignKey(
                    name: "fk_hoa_fee_properties_property_id",
                    column: x => x.property_id,
                    principalTable: "property",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "source_listing",
            columns: table => new
            {
                id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                property_id = table.Column<int>(type: "integer", nullable: false),
                source = table.Column<string>(type: "text", nullable: false),
                source_key = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                url = table.Column<string>(type: "text", nullable: true),
                is_favorite = table.Column<bool>(type: "boolean", nullable: false),
                first_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                last_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                availability = table.Column<string>(type: "text", nullable: false),
                list_price = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: true),
                previous_list_price = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: true),
                last_change = table.Column<string>(type: "text", nullable: true),
                last_change_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                tax_annual_amount = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: true),
                tax_year = table.Column<int>(type: "integer", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_source_listing", x => x.id);
                table.CheckConstraint("ck_sourcelisting_availability", "availability in ('unknown','coming_soon','active','active_under_contract','pending','hold','closed','canceled','expired','withdrawn','deleted')");
                table.CheckConstraint("ck_sourcelisting_source", "source in ('one_home','zillow','manual')");
                table.ForeignKey(
                    name: "fk_source_listing_property_property_id",
                    column: x => x.property_id,
                    principalTable: "property",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "household_property",
            columns: table => new
            {
                id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                search_profile_id = table.Column<int>(type: "integer", nullable: false),
                property_id = table.Column<int>(type: "integer", nullable: false),
                nickname = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                stage = table.Column<string>(type: "text", nullable: false),
                stage_changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                pass_reasons = table.Column<List<string>>(type: "text[]", nullable: false),
                pass_note = table.Column<string>(type: "text", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_household_property", x => x.id);
                table.CheckConstraint("ck_household_property_pass_reasons", "pass_reasons <@ ARRAY['price','location','condition','layout','hoa_fees','outside_lot','neighborhood','other','no_longer_available','imported_unspecified']::text[]");
                table.CheckConstraint("ck_householdproperty_stage", "stage in ('new_candidate','passed','want_to_tour','toured_candidate','toured_discarded','want_to_offer','offered','under_contract','closed','lost')");
                table.ForeignKey(
                    name: "fk_household_property_properties_property_id",
                    column: x => x.property_id,
                    principalTable: "property",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_household_property_search_profiles_search_profile_id",
                    column: x => x.search_profile_id,
                    principalTable: "search_profile",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "member",
            columns: table => new
            {
                id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                search_profile_id = table.Column<int>(type: "integer", nullable: false),
                display_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                role = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_member", x => x.id);
                table.CheckConstraint("ck_member_role", "role in ('buyer','agent')");
                table.ForeignKey(
                    name: "fk_member_search_profiles_search_profile_id",
                    column: x => x.search_profile_id,
                    principalTable: "search_profile",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "rating_category",
            columns: table => new
            {
                id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                search_profile_id = table.Column<int>(type: "integer", nullable: false),
                name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                weight = table.Column<decimal>(type: "numeric(6,2)", precision: 6, scale: 2, nullable: false),
                sort_order = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_rating_category", x => x.id);
                table.CheckConstraint("ck_rating_category_weight", "weight >= 0");
                table.ForeignKey(
                    name: "fk_rating_category_search_profiles_search_profile_id",
                    column: x => x.search_profile_id,
                    principalTable: "search_profile",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "change_event",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                property_id = table.Column<int>(type: "integer", nullable: false),
                source_listing_id = table.Column<int>(type: "integer", nullable: true),
                kind = table.Column<string>(type: "text", nullable: false),
                detected_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                old_value = table.Column<string>(type: "text", nullable: true),
                new_value = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_change_event", x => x.id);
                table.CheckConstraint("ck_changeevent_kind", "kind in ('new_listing','price_change','back_on_market','availability_change','favorited','unfavorited')");
                table.ForeignKey(
                    name: "fk_change_event_properties_property_id",
                    column: x => x.property_id,
                    principalTable: "property",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_change_event_source_listings_source_listing_id",
                    column: x => x.source_listing_id,
                    principalTable: "source_listing",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "listing_snapshot",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                source_listing_id = table.Column<int>(type: "integer", nullable: false),
                captured_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                availability = table.Column<string>(type: "text", nullable: false),
                list_price = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: true),
                previous_list_price = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: true),
                last_change = table.Column<string>(type: "text", nullable: true),
                last_change_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                hoa_monthly_equivalent = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: true),
                tax_annual_amount = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_listing_snapshot", x => x.id);
                table.CheckConstraint("ck_listingsnapshot_availability", "availability in ('unknown','coming_soon','active','active_under_contract','pending','hold','closed','canceled','expired','withdrawn','deleted')");
                table.ForeignKey(
                    name: "fk_listing_snapshot_source_listings_source_listing_id",
                    column: x => x.source_listing_id,
                    principalTable: "source_listing",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "assessment",
            columns: table => new
            {
                id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                member_id = table.Column<int>(type: "integer", nullable: false),
                property_id = table.Column<int>(type: "integer", nullable: false),
                notes = table.Column<string>(type: "text", nullable: true),
                rank = table.Column<int>(type: "integer", nullable: true),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_assessment", x => x.id);
                table.CheckConstraint("ck_assessment_rank", "rank is null or rank > 0");
                table.ForeignKey(
                    name: "fk_assessment_members_member_id",
                    column: x => x.member_id,
                    principalTable: "member",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_assessment_properties_property_id",
                    column: x => x.property_id,
                    principalTable: "property",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "stage_history",
            columns: table => new
            {
                id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                search_profile_id = table.Column<int>(type: "integer", nullable: false),
                property_id = table.Column<int>(type: "integer", nullable: false),
                from_stage = table.Column<string>(type: "text", nullable: true),
                to_stage = table.Column<string>(type: "text", nullable: false),
                member_id = table.Column<int>(type: "integer", nullable: true),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                note = table.Column<string>(type: "text", nullable: true),
                reasons = table.Column<List<string>>(type: "text[]", nullable: false),
                confirmed_by_member_id = table.Column<int>(type: "integer", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_stage_history", x => x.id);
                table.CheckConstraint("ck_stagehistory_to_stage", "to_stage in ('new_candidate','passed','want_to_tour','toured_candidate','toured_discarded','want_to_offer','offered','under_contract','closed','lost')");
                table.ForeignKey(
                    name: "fk_stage_history_member_member_id",
                    column: x => x.member_id,
                    principalTable: "member",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_stage_history_property_property_id",
                    column: x => x.property_id,
                    principalTable: "property",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_stage_history_search_profile_search_profile_id",
                    column: x => x.search_profile_id,
                    principalTable: "search_profile",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "rating",
            columns: table => new
            {
                assessment_id = table.Column<int>(type: "integer", nullable: false),
                category_id = table.Column<int>(type: "integer", nullable: false),
                value = table.Column<string>(type: "text", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_rating", x => new { x.assessment_id, x.category_id });
                table.CheckConstraint("ck_rating_value", "value in ('low','med','high')");
                table.ForeignKey(
                    name: "fk_rating_assessment_assessment_id",
                    column: x => x.assessment_id,
                    principalTable: "assessment",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_rating_rating_categories_category_id",
                    column: x => x.category_id,
                    principalTable: "rating_category",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "ix_assessment_member_id_property_id",
            table: "assessment",
            columns: new[] { "member_id", "property_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_assessment_property_id",
            table: "assessment",
            column: "property_id");

        migrationBuilder.CreateIndex(
            name: "ix_change_event_property_id_detected_at",
            table: "change_event",
            columns: new[] { "property_id", "detected_at" });

        migrationBuilder.CreateIndex(
            name: "ix_change_event_source_listing_id",
            table: "change_event",
            column: "source_listing_id");

        migrationBuilder.CreateIndex(
            name: "ix_hoa_fee_property_id_source_name",
            table: "hoa_fee",
            columns: new[] { "property_id", "source", "name" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_household_property_property_id",
            table: "household_property",
            column: "property_id");

        migrationBuilder.CreateIndex(
            name: "ix_household_property_search_profile_id_property_id",
            table: "household_property",
            columns: new[] { "search_profile_id", "property_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_listing_snapshot_source_listing_id_captured_at",
            table: "listing_snapshot",
            columns: new[] { "source_listing_id", "captured_at" });

        migrationBuilder.CreateIndex(
            name: "ix_member_search_profile_id",
            table: "member",
            column: "search_profile_id");

        migrationBuilder.CreateIndex(
            name: "ix_property_mls_number",
            table: "property",
            column: "mls_number",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_rating_category_id",
            table: "rating",
            column: "category_id");

        migrationBuilder.CreateIndex(
            name: "ix_rating_category_search_profile_id_name",
            table: "rating_category",
            columns: new[] { "search_profile_id", "name" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_source_listing_property_id",
            table: "source_listing",
            column: "property_id");

        migrationBuilder.CreateIndex(
            name: "ix_source_listing_source_source_key",
            table: "source_listing",
            columns: new[] { "source", "source_key" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_stage_history_member_id",
            table: "stage_history",
            column: "member_id");

        migrationBuilder.CreateIndex(
            name: "ix_stage_history_property_id",
            table: "stage_history",
            column: "property_id");

        migrationBuilder.CreateIndex(
            name: "ix_stage_history_search_profile_id_property_id_at",
            table: "stage_history",
            columns: new[] { "search_profile_id", "property_id", "at" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "change_event");

        migrationBuilder.DropTable(
            name: "hoa_fee");

        migrationBuilder.DropTable(
            name: "household_property");

        migrationBuilder.DropTable(
            name: "listing_snapshot");

        migrationBuilder.DropTable(
            name: "rating");

        migrationBuilder.DropTable(
            name: "stage_history");

        migrationBuilder.DropTable(
            name: "source_listing");

        migrationBuilder.DropTable(
            name: "assessment");

        migrationBuilder.DropTable(
            name: "rating_category");

        migrationBuilder.DropTable(
            name: "member");

        migrationBuilder.DropTable(
            name: "property");

        migrationBuilder.DropTable(
            name: "search_profile");
    }
}
