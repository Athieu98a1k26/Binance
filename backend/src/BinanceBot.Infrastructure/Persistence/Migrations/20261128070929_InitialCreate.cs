using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace BinanceBot.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "bot_control",
                columns: table => new
                {
                    Mode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    EntriesPaused = table.Column<bool>(type: "boolean", nullable: false),
                    PauseReason = table.Column<string>(type: "text", nullable: true),
                    StopFailureLock = table.Column<bool>(type: "boolean", nullable: false),
                    StopFailureReason = table.Column<string>(type: "text", nullable: true),
                    DrawdownLock = table.Column<bool>(type: "boolean", nullable: false),
                    AccountConfigVerified = table.Column<bool>(type: "boolean", nullable: false),
                    AccountConfigError = table.Column<string>(type: "text", nullable: true),
                    LastProcessedBarTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DayStartDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DayStartEquity = table.Column<decimal>(type: "numeric(38,18)", precision: 38, scale: 18, nullable: false),
                    PeakEquity = table.Column<decimal>(type: "numeric(38,18)", precision: 38, scale: 18, nullable: false),
                    ActiveStopPrice = table.Column<decimal>(type: "numeric(38,18)", precision: 38, scale: 18, nullable: true),
                    ActiveStopClientId = table.Column<string>(type: "text", nullable: true),
                    DailyLimitNotifiedDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ConnectionAlertActive = table.Column<bool>(type: "boolean", nullable: false),
                    LastExchangeContact = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    NextFundingTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastMinuteBarFed = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastSignal = table.Column<string>(type: "text", nullable: true),
                    StartedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_bot_control", x => x.Mode);
                });

            migrationBuilder.CreateTable(
                name: "demo_verifications",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Symbol = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    RanAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    AccountConfigOk = table.Column<bool>(type: "boolean", nullable: false),
                    EntryFilled = table.Column<bool>(type: "boolean", nullable: false),
                    StopPlacedAndVerified = table.Column<bool>(type: "boolean", nullable: false),
                    DuplicateSubmitPrevented = table.Column<bool>(type: "boolean", nullable: false),
                    ClosedWithReduceOnly = table.Column<bool>(type: "boolean", nullable: false),
                    FlatAfterClose = table.Column<bool>(type: "boolean", nullable: false),
                    StopsCanceledAfterClose = table.Column<bool>(type: "boolean", nullable: false),
                    ReconcileClean = table.Column<bool>(type: "boolean", nullable: false),
                    Log = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_demo_verifications", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "events",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Time = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Mode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Kind = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    Level = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    Message = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_events", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "holdout_ledger",
                columns: table => new
                {
                    Key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    PreRegistrationHash = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    OpenedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Summary = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_holdout_ledger", x => x.Key);
                });

            migrationBuilder.CreateTable(
                name: "live_approvals",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ApprovedBy = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ApprovedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Note = table.Column<string>(type: "text", nullable: false),
                    DemoVerificationId = table.Column<long>(type: "bigint", nullable: false),
                    ResearchHash = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Revoked = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_live_approvals", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "order_journal",
                columns: table => new
                {
                    ClientOrderId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Mode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Symbol = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Side = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    Quantity = table.Column<decimal>(type: "numeric(38,18)", precision: 38, scale: 18, nullable: false),
                    TriggerPrice = table.Column<decimal>(type: "numeric(38,18)", precision: 38, scale: 18, nullable: true),
                    ReduceOnly = table.Column<bool>(type: "boolean", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ExchangeOrderId = table.Column<long>(type: "bigint", nullable: true),
                    ExecutedQty = table.Column<decimal>(type: "numeric(38,18)", precision: 38, scale: 18, nullable: false),
                    AvgPrice = table.Column<decimal>(type: "numeric(38,18)", precision: 38, scale: 18, nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    Error = table.Column<string>(type: "text", nullable: true),
                    Note = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_order_journal", x => x.ClientOrderId);
                });

            migrationBuilder.CreateTable(
                name: "paper_state",
                columns: table => new
                {
                    Mode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Json = table.Column<string>(type: "text", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_paper_state", x => x.Mode);
                });

            migrationBuilder.CreateTable(
                name: "reports",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Hash = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    GeneratedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Symbol = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Interval = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    Passed = table.Column<bool>(type: "boolean", nullable: false),
                    VerdictMessage = table.Column<string>(type: "text", nullable: false),
                    Json = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_reports", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "snapshots",
                columns: table => new
                {
                    Mode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Json = table.Column<string>(type: "text", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_snapshots", x => x.Mode);
                });

            migrationBuilder.CreateIndex(
                name: "IX_demo_verifications_Symbol_RanAt",
                table: "demo_verifications",
                columns: new[] { "Symbol", "RanAt" });

            migrationBuilder.CreateIndex(
                name: "IX_events_Mode_Time",
                table: "events",
                columns: new[] { "Mode", "Time" });

            migrationBuilder.CreateIndex(
                name: "IX_live_approvals_ApprovedAt",
                table: "live_approvals",
                column: "ApprovedAt");

            migrationBuilder.CreateIndex(
                name: "IX_order_journal_Mode_Symbol_Status",
                table: "order_journal",
                columns: new[] { "Mode", "Symbol", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_reports_GeneratedAt",
                table: "reports",
                column: "GeneratedAt");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "bot_control");

            migrationBuilder.DropTable(
                name: "demo_verifications");

            migrationBuilder.DropTable(
                name: "events");

            migrationBuilder.DropTable(
                name: "holdout_ledger");

            migrationBuilder.DropTable(
                name: "live_approvals");

            migrationBuilder.DropTable(
                name: "order_journal");

            migrationBuilder.DropTable(
                name: "paper_state");

            migrationBuilder.DropTable(
                name: "reports");

            migrationBuilder.DropTable(
                name: "snapshots");
        }
    }
}
