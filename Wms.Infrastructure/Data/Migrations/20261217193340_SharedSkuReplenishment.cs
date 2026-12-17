using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wms.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class SharedSkuReplenishment : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ReplenishmentTasks_PickingAssemblies_PickingAssemblyId",
                table: "ReplenishmentTasks");

            migrationBuilder.DropIndex(
                name: "IX_ReplenishmentTasks_PickingAssemblyId",
                table: "ReplenishmentTasks");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ReplenishmentTasks_Quantity",
                table: "ReplenishmentTasks");

            migrationBuilder.DropColumn(
                name: "PickingAssemblyId",
                table: "ReplenishmentTasks");

            migrationBuilder.CreateTable(
                name: "ReplenishmentCancellationWaits",
                columns: table => new
                {
                    PickingAssemblyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReplenishmentSourceCycleId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReplenishmentCancellationWaits", x => new { x.PickingAssemblyId, x.ReplenishmentSourceCycleId });
                    table.ForeignKey(
                        name: "FK_ReplenishmentCancellationWaits_PickingAssemblies_PickingAssemblyId",
                        column: x => x.PickingAssemblyId,
                        principalTable: "PickingAssemblies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReplenishmentCancellationWaits_ReplenishmentSourceCycles_ReplenishmentSourceCycleId",
                        column: x => x.ReplenishmentSourceCycleId,
                        principalTable: "ReplenishmentSourceCycles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ReplenishmentContributions",
                columns: table => new
                {
                    ReplenishmentTaskId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PickingAssemblyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderedQuantity = table.Column<decimal>(type: "decimal(15,3)", precision: 15, scale: 3, nullable: false),
                    RemainingQuantity = table.Column<decimal>(type: "decimal(15,3)", precision: 15, scale: 3, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReplenishmentContributions", x => new { x.ReplenishmentTaskId, x.PickingAssemblyId });
                    table.CheckConstraint("CK_ReplenishmentContributions_Quantity", "[OrderedQuantity] >= 0 AND [RemainingQuantity] >= 0 AND [RemainingQuantity] <= [OrderedQuantity]");
                    table.ForeignKey(
                        name: "FK_ReplenishmentContributions_PickingAssemblies_PickingAssemblyId",
                        column: x => x.PickingAssemblyId,
                        principalTable: "PickingAssemblies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReplenishmentContributions_ReplenishmentTasks_ReplenishmentTaskId",
                        column: x => x.ReplenishmentTaskId,
                        principalTable: "ReplenishmentTasks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ReplenishmentRechecks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WarehouseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StockKeepingUnitId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Fact = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    CommandUserId = table.Column<string>(type: "nvarchar(36)", maxLength: 36, nullable: false),
                    RequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ResourceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    AvailableAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ProcessedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    FailedAttempts = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReplenishmentRechecks", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ReplenishmentTransferAllocations",
                columns: table => new
                {
                    ReplenishmentTransferId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PickingAssemblyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Quantity = table.Column<decimal>(type: "decimal(15,3)", precision: 15, scale: 3, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReplenishmentTransferAllocations", x => new { x.ReplenishmentTransferId, x.PickingAssemblyId });
                    table.CheckConstraint("CK_ReplenishmentTransferAllocations_Quantity", "[Quantity] > 0");
                    table.ForeignKey(
                        name: "FK_ReplenishmentTransferAllocations_PickingAssemblies_PickingAssemblyId",
                        column: x => x.PickingAssemblyId,
                        principalTable: "PickingAssemblies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReplenishmentTransferAllocations_ReplenishmentTransfers_ReplenishmentTransferId",
                        column: x => x.ReplenishmentTransferId,
                        principalTable: "ReplenishmentTransfers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "UX_ReplenishmentTasks_OrderedWarehouseSku",
                table: "ReplenishmentTasks",
                columns: new[] { "WarehouseId", "StockKeepingUnitId" },
                unique: true,
                filter: "[Status] = 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ReplenishmentTasks_Quantity",
                table: "ReplenishmentTasks",
                sql: "[OrderedQuantity] > 0 AND [TransferredQuantity] >= 0");

            migrationBuilder.CreateIndex(
                name: "IX_ReplenishmentCancellationWaits_ReplenishmentSourceCycleId",
                table: "ReplenishmentCancellationWaits",
                column: "ReplenishmentSourceCycleId");

            migrationBuilder.CreateIndex(
                name: "IX_ReplenishmentContributions_PickingAssemblyId",
                table: "ReplenishmentContributions",
                column: "PickingAssemblyId");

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

            migrationBuilder.CreateIndex(
                name: "IX_ReplenishmentTransferAllocations_PickingAssemblyId",
                table: "ReplenishmentTransferAllocations",
                column: "PickingAssemblyId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ReplenishmentCancellationWaits");

            migrationBuilder.DropTable(
                name: "ReplenishmentContributions");

            migrationBuilder.DropTable(
                name: "ReplenishmentRechecks");

            migrationBuilder.DropTable(
                name: "ReplenishmentTransferAllocations");

            migrationBuilder.DropIndex(
                name: "UX_ReplenishmentTasks_OrderedWarehouseSku",
                table: "ReplenishmentTasks");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ReplenishmentTasks_Quantity",
                table: "ReplenishmentTasks");

            migrationBuilder.AddColumn<Guid>(
                name: "PickingAssemblyId",
                table: "ReplenishmentTasks",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.CreateIndex(
                name: "IX_ReplenishmentTasks_PickingAssemblyId",
                table: "ReplenishmentTasks",
                column: "PickingAssemblyId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ReplenishmentTasks_Quantity",
                table: "ReplenishmentTasks",
                sql: "[OrderedQuantity] > 0 AND [TransferredQuantity] >= 0 AND [TransferredQuantity] <= [OrderedQuantity]");

            migrationBuilder.AddForeignKey(
                name: "FK_ReplenishmentTasks_PickingAssemblies_PickingAssemblyId",
                table: "ReplenishmentTasks",
                column: "PickingAssemblyId",
                principalTable: "PickingAssemblies",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}
