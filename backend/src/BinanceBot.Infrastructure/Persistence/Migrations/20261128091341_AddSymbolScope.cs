using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BinanceBot.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSymbolScope : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropPrimaryKey(
                name: "PK_snapshots",
                table: "snapshots");

            migrationBuilder.DropPrimaryKey(
                name: "PK_paper_state",
                table: "paper_state");

            migrationBuilder.DropIndex(
                name: "IX_events_Mode_Time",
                table: "events");

            migrationBuilder.DropPrimaryKey(
                name: "PK_bot_control",
                table: "bot_control");

            migrationBuilder.AddColumn<string>(
                name: "Symbol",
                table: "snapshots",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "Symbol",
                table: "paper_state",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "Symbol",
                table: "events",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "Symbol",
                table: "bot_control",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddPrimaryKey(
                name: "PK_snapshots",
                table: "snapshots",
                columns: new[] { "Mode", "Symbol" });

            migrationBuilder.AddPrimaryKey(
                name: "PK_paper_state",
                table: "paper_state",
                columns: new[] { "Mode", "Symbol" });

            migrationBuilder.AddPrimaryKey(
                name: "PK_bot_control",
                table: "bot_control",
                columns: new[] { "Mode", "Symbol" });

            migrationBuilder.CreateIndex(
                name: "IX_events_Mode_Symbol_Time",
                table: "events",
                columns: new[] { "Mode", "Symbol", "Time" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropPrimaryKey(
                name: "PK_snapshots",
                table: "snapshots");

            migrationBuilder.DropPrimaryKey(
                name: "PK_paper_state",
                table: "paper_state");

            migrationBuilder.DropIndex(
                name: "IX_events_Mode_Symbol_Time",
                table: "events");

            migrationBuilder.DropPrimaryKey(
                name: "PK_bot_control",
                table: "bot_control");

            migrationBuilder.DropColumn(
                name: "Symbol",
                table: "snapshots");

            migrationBuilder.DropColumn(
                name: "Symbol",
                table: "paper_state");

            migrationBuilder.DropColumn(
                name: "Symbol",
                table: "events");

            migrationBuilder.DropColumn(
                name: "Symbol",
                table: "bot_control");

            migrationBuilder.AddPrimaryKey(
                name: "PK_snapshots",
                table: "snapshots",
                column: "Mode");

            migrationBuilder.AddPrimaryKey(
                name: "PK_paper_state",
                table: "paper_state",
                column: "Mode");

            migrationBuilder.AddPrimaryKey(
                name: "PK_bot_control",
                table: "bot_control",
                column: "Mode");

            migrationBuilder.CreateIndex(
                name: "IX_events_Mode_Time",
                table: "events",
                columns: new[] { "Mode", "Time" });
        }
    }
}
