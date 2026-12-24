using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wms.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class WarehouseEventReservationDispatch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ReplenishmentRechecks");

            migrationBuilder.AddColumn<Guid>(
                name: "ActiveSelectionId",
                table: "PickingAssemblies",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "RouteRevision",
                table: "PickingAssemblies",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.CreateTable(
                name: "PickingSourceSelections",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PickingAssemblyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<string>(type: "nvarchar(36)", maxLength: 36, nullable: false),
                    OperationalRevision = table.Column<long>(type: "bigint", nullable: false),
                    StorageLocationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StockKeepingUnitId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ExpirationDate = table.Column<DateOnly>(type: "date", nullable: true),
                    SelectedQuantity = table.Column<decimal>(type: "decimal(15,3)", precision: 15, scale: 3, nullable: false),
                    ExpectedPhysicalQuantity = table.Column<decimal>(type: "decimal(15,3)", precision: 15, scale: 3, nullable: false),
                    SelectedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ConsumedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PickingSourceSelections", x => x.Id);
                    table.CheckConstraint("CK_PickingSourceSelections_Quantity", "[SelectedQuantity] > 0 AND [ExpectedPhysicalQuantity] >= 0 AND [OperationalRevision] >= 0");
                    table.ForeignKey(
                        name: "FK_PickingSourceSelections_PickingAssemblies_PickingAssemblyId",
                        column: x => x.PickingAssemblyId,
                        principalTable: "PickingAssemblies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PickingSourceSelections_StockKeepingUnits_StockKeepingUnitId",
                        column: x => x.StockKeepingUnitId,
                        principalTable: "StockKeepingUnits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PickingSourceSelections_StorageLocations_StorageLocationId",
                        column: x => x.StorageLocationId,
                        principalTable: "StorageLocations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "WarehouseEventCalendars",
                columns: table => new
                {
                    Key = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    LastLocalDate = table.Column<DateOnly>(type: "date", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WarehouseEventCalendars", x => x.Key);
                });

            migrationBuilder.CreateTable(
                name: "WarehouseEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EventType = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    WarehouseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StockKeepingUnitId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    SourceCommandType = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    SourceUserId = table.Column<string>(type: "nvarchar(36)", maxLength: 36, nullable: false),
                    SourceRequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ResourceId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    OccurredAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WarehouseEvents", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "WarehouseEventProcessing",
                columns: table => new
                {
                    WarehouseEventId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    HandlerKey = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    AvailableAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ProcessedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    FailedAttempts = table.Column<long>(type: "bigint", nullable: false),
                    LastError = table.Column<string>(type: "nvarchar(1024)", maxLength: 1024, nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WarehouseEventProcessing", x => new { x.WarehouseEventId, x.HandlerKey });
                    table.CheckConstraint("CK_WarehouseEventProcessing_FailedAttempts", "[FailedAttempts] >= 0");
                    table.ForeignKey(
                        name: "FK_WarehouseEventProcessing_WarehouseEvents_WarehouseEventId",
                        column: x => x.WarehouseEventId,
                        principalTable: "WarehouseEvents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PickingAssemblies_ActiveSelectionId",
                table: "PickingAssemblies",
                column: "ActiveSelectionId");

            migrationBuilder.CreateIndex(
                name: "IX_PickingSourceSelections_PickingAssemblyId",
                table: "PickingSourceSelections",
                column: "PickingAssemblyId");

            migrationBuilder.CreateIndex(
                name: "IX_PickingSourceSelections_StockKeepingUnitId",
                table: "PickingSourceSelections",
                column: "StockKeepingUnitId");

            migrationBuilder.CreateIndex(
                name: "IX_PickingSourceSelections_StorageLocationId",
                table: "PickingSourceSelections",
                column: "StorageLocationId");

            migrationBuilder.CreateIndex(
                name: "IX_WarehouseEventProcessing_AvailableAtUtc_WarehouseEventId_HandlerKey",
                table: "WarehouseEventProcessing",
                columns: new[] { "AvailableAtUtc", "WarehouseEventId", "HandlerKey" },
                filter: "[ProcessedAtUtc] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_WarehouseEventProcessing_WarehouseEventId_ProcessedAtUtc",
                table: "WarehouseEventProcessing",
                columns: new[] { "WarehouseEventId", "ProcessedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "UX_WarehouseEvents_Fact",
                table: "WarehouseEvents",
                columns: new[] { "EventType", "SourceCommandType", "SourceUserId", "SourceRequestId", "WarehouseId", "StockKeepingUnitId" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_PickingAssemblies_PickingSourceSelections_ActiveSelectionId",
                table: "PickingAssemblies",
                column: "ActiveSelectionId",
                principalTable: "PickingSourceSelections",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_PickingAssemblies_PickingSourceSelections_ActiveSelectionId",
                table: "PickingAssemblies");

            migrationBuilder.DropTable(
                name: "PickingSourceSelections");

            migrationBuilder.DropTable(
                name: "WarehouseEventCalendars");

            migrationBuilder.DropTable(
                name: "WarehouseEventProcessing");

            migrationBuilder.DropTable(
                name: "WarehouseEvents");

            migrationBuilder.DropIndex(
                name: "IX_PickingAssemblies_ActiveSelectionId",
                table: "PickingAssemblies");

            migrationBuilder.DropColumn(
                name: "ActiveSelectionId",
                table: "PickingAssemblies");

            migrationBuilder.DropColumn(
                name: "RouteRevision",
                table: "PickingAssemblies");

            migrationBuilder.CreateTable(
                name: "ReplenishmentRechecks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AvailableAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CommandUserId = table.Column<string>(type: "nvarchar(36)", maxLength: 36, nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Fact = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    FailedAttempts = table.Column<int>(type: "int", nullable: false),
                    ProcessedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ResourceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StockKeepingUnitId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WarehouseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReplenishmentRechecks", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ReplenishmentRechecks_AvailableAtUtc_Id",
                table: "ReplenishmentRechecks",
                columns: new[] { "AvailableAtUtc", "Id" },
                filter: "[ProcessedAtUtc] IS NULL");

            migrationBuilder.CreateIndex(
                name: "UX_ReplenishmentRechecks_Fact",
                table: "ReplenishmentRechecks",
                columns: new[] { "Fact", "CommandUserId", "RequestId", "WarehouseId", "StockKeepingUnitId" },
                unique: true);
        }
    }
}
