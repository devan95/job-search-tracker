using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JobSearchTracker.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddEmployerSourceSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AtsType",
                table: "employers",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BoardId",
                table: "employers",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CareerUrl",
                table: "employers",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Website",
                table: "employers",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_employers_ats_type_values",
                table: "employers",
                sql: "\"AtsType\" IS NULL OR \"AtsType\" IN ('greenhouse', 'lever', 'ashby', 'other')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_employers_board_id_needs_ats",
                table: "employers",
                sql: "\"BoardId\" IS NULL OR \"AtsType\" IN ('greenhouse', 'lever', 'ashby')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_employers_ats_type_values",
                table: "employers");

            migrationBuilder.DropCheckConstraint(
                name: "CK_employers_board_id_needs_ats",
                table: "employers");

            migrationBuilder.DropColumn(
                name: "AtsType",
                table: "employers");

            migrationBuilder.DropColumn(
                name: "BoardId",
                table: "employers");

            migrationBuilder.DropColumn(
                name: "CareerUrl",
                table: "employers");

            migrationBuilder.DropColumn(
                name: "Website",
                table: "employers");
        }
    }
}
