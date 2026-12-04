using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wms.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddOperatorTransitLocations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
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
                name: "IX_OperatorTransitLocations_UserId",
                table: "OperatorTransitLocations",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "UX_OperatorTransitLocations_StorageLocationId",
                table: "OperatorTransitLocations",
                column: "StorageLocationId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OperatorTransitLocations");

            migrationBuilder.DropIndex(
                name: "UX_Zones_TransitWarehouse",
                table: "Zones");
        }
    }
}
