using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wms.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddWarehouseOperationalSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsActive",
                table: "Warehouses",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "Type",
                table: "Warehouses",
                type: "int",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Warehouses_OperationalType",
                table: "Warehouses",
                sql: "([Type] IS NULL AND [IsActive] = 0) OR ([Type] IS NOT NULL AND [Type] IN (1, 2))");

            // Legacy Store and Monitor assignments. Never create missing 1C catalog rows.
            migrationBuilder.Sql("""
                UPDATE [Warehouses] SET [IsActive] = 1, [Type] = 2
                WHERE [Id] = 'B9DF4054-74A3-11E0-AB18-000C29DCD88A';
                UPDATE [Warehouses] SET [IsActive] = 1, [Type] = 1
                WHERE [Id] = 'C70E495D-E705-11EC-BAAE-00155D01D105';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Warehouses_OperationalType",
                table: "Warehouses");

            migrationBuilder.DropColumn(
                name: "IsActive",
                table: "Warehouses");

            migrationBuilder.DropColumn(
                name: "Type",
                table: "Warehouses");
        }
    }
}
