using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wms.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddWarehouseQueueDiscrepancyReasons : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "WarehouseQueueDiscrepancyReasons",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Applicability = table.Column<int>(type: "int", nullable: false),
                    DeletionMark = table.Column<bool>(type: "bit", nullable: false),
                    OperationalRevision = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WarehouseQueueDiscrepancyReasons", x => x.Id);
                    table.CheckConstraint("CK_WarehouseQueueDiscrepancyReasons_Applicability", "[Applicability] IN (1, 2, 3)");
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "WarehouseQueueDiscrepancyReasons");
        }
    }
}
