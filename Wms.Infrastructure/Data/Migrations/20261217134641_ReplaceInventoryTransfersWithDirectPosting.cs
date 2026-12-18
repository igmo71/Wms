using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wms.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class ReplaceInventoryTransfersWithDirectPosting : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_InventoryTransfers_StorageLocations_TransitStorageLocationId",
                table: "InventoryTransfers");

            migrationBuilder.DropTable(
                name: "OperatorTransitLocations");

            migrationBuilder.DropIndex(
                name: "UX_Zones_TransitWarehouse",
                table: "Zones");

            migrationBuilder.DropIndex(
                name: "IX_InventoryTransfers_TransitStorageLocationId",
                table: "InventoryTransfers");

            migrationBuilder.DropColumn(
                name: "CompletedAtUtc",
                table: "InventoryTransfers");

            migrationBuilder.DropColumn(
                name: "CompletedBy",
                table: "InventoryTransfers");

            migrationBuilder.DropColumn(
                name: "RowVersion",
                table: "InventoryTransfers");

            migrationBuilder.DropColumn(
                name: "StartedAtUtc",
                table: "InventoryTransfers");

            migrationBuilder.DropColumn(
                name: "StartedBy",
                table: "InventoryTransfers");

            migrationBuilder.DropColumn(
                name: "Status",
                table: "InventoryTransfers");

            migrationBuilder.DropColumn(
                name: "TransitStorageLocationId",
                table: "InventoryTransfers");

            migrationBuilder.DropColumn(
                name: "UpdatedAtUtc",
                table: "InventoryTransfers");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CompletedAtUtc",
                table: "InventoryTransfers",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CompletedBy",
                table: "InventoryTransfers",
                type: "nvarchar(36)",
                maxLength: 36,
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "RowVersion",
                table: "InventoryTransfers",
                type: "rowversion",
                rowVersion: true,
                nullable: false,
                defaultValue: new byte[0]);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "StartedAtUtc",
                table: "InventoryTransfers",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StartedBy",
                table: "InventoryTransfers",
                type: "nvarchar(36)",
                maxLength: 36,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Status",
                table: "InventoryTransfers",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "TransitStorageLocationId",
                table: "InventoryTransfers",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "UpdatedAtUtc",
                table: "InventoryTransfers",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "OperatorTransitLocations",
                columns: table => new
                {
                    WarehouseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    StorageLocationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OperatorTransitLocations", x => new { x.WarehouseId, x.UserId });
                    table.CheckConstraint("CK_OperatorTransitLocations_UserIdLength", "DATALENGTH([UserId]) BETWEEN 2 AND 72");
                    table.ForeignKey(
                        name: "FK_OperatorTransitLocations_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OperatorTransitLocations_StorageLocations_StorageLocationId",
                        column: x => x.StorageLocationId,
                        principalTable: "StorageLocations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OperatorTransitLocations_Warehouses_WarehouseId",
                        column: x => x.WarehouseId,
                        principalTable: "Warehouses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "UX_Zones_TransitWarehouse",
                table: "Zones",
                column: "WarehouseId",
                unique: true,
                filter: "[Type] = 2");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryTransfers_TransitStorageLocationId",
                table: "InventoryTransfers",
                column: "TransitStorageLocationId",
                unique: true,
                filter: "[TransitStorageLocationId] IS NOT NULL AND [Status] IN (0, 1)");

            migrationBuilder.CreateIndex(
                name: "IX_OperatorTransitLocations_UserId",
                table: "OperatorTransitLocations",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "UX_OperatorTransitLocations_StorageLocationId",
                table: "OperatorTransitLocations",
                column: "StorageLocationId",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_InventoryTransfers_StorageLocations_TransitStorageLocationId",
                table: "InventoryTransfers",
                column: "TransitStorageLocationId",
                principalTable: "StorageLocations",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}
