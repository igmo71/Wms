using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wms.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class SingleSkuReplenishment : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_ReplenishmentTasks_OrderedWarehouseSku",
                table: "ReplenishmentTasks");

            migrationBuilder.AddColumn<string>(
                name: "Number",
                table: "ReplenishmentTasks",
                type: "nvarchar(13)",
                maxLength: 13,
                nullable: false);

            migrationBuilder.CreateTable(
                name: "PickingReplenishmentResults",
                columns: table => new
                {
                    PickingAssemblyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StockKeepingUnitId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReplenishmentTaskId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PickingReplenishmentResults", x => new { x.PickingAssemblyId, x.StockKeepingUnitId });
                    table.ForeignKey(
                        name: "FK_PickingReplenishmentResults_PickingAssemblies_PickingAssemblyId",
                        column: x => x.PickingAssemblyId,
                        principalTable: "PickingAssemblies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PickingReplenishmentResults_ReplenishmentTasks_ReplenishmentTaskId",
                        column: x => x.ReplenishmentTaskId,
                        principalTable: "ReplenishmentTasks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PickingReplenishmentResults_StockKeepingUnits_StockKeepingUnitId",
                        column: x => x.StockKeepingUnitId,
                        principalTable: "StockKeepingUnits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "UX_ReplenishmentTasks_Number",
                table: "ReplenishmentTasks",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_ReplenishmentTasks_OpenWarehouseSku",
                table: "ReplenishmentTasks",
                columns: new[] { "WarehouseId", "StockKeepingUnitId" },
                unique: true,
                filter: "[Status] IN (0, 1)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ReplenishmentTasks_NumberFormat",
                table: "ReplenishmentTasks",
                sql: "LEN([Number]) = 13 AND [Number] LIKE '[0-9][0-9][0-9][0-9][0-9][0-9]-[0-9][0-9][0-9][0-9][0-9][0-9]'");

            migrationBuilder.CreateIndex(
                name: "IX_PickingReplenishmentResults_ReplenishmentTaskId",
                table: "PickingReplenishmentResults",
                column: "ReplenishmentTaskId");

            migrationBuilder.CreateIndex(
                name: "IX_PickingReplenishmentResults_StockKeepingUnitId",
                table: "PickingReplenishmentResults",
                column: "StockKeepingUnitId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PickingReplenishmentResults");

            migrationBuilder.DropIndex(
                name: "UX_ReplenishmentTasks_Number",
                table: "ReplenishmentTasks");

            migrationBuilder.DropIndex(
                name: "UX_ReplenishmentTasks_OpenWarehouseSku",
                table: "ReplenishmentTasks");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ReplenishmentTasks_NumberFormat",
                table: "ReplenishmentTasks");

            migrationBuilder.DropColumn(
                name: "Number",
                table: "ReplenishmentTasks");

            migrationBuilder.CreateIndex(
                name: "UX_ReplenishmentTasks_OrderedWarehouseSku",
                table: "ReplenishmentTasks",
                columns: new[] { "WarehouseId", "StockKeepingUnitId" },
                unique: true,
                filter: "[Status] = 0");
        }
    }
}
