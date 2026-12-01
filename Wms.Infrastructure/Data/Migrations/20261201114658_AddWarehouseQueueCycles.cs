using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wms.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddWarehouseQueueCycles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_WarehouseQueueTransitions_Kind_RefKey_Action",
                table: "WarehouseQueueTransitions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_WarehouseQueueTransitions_Milestones",
                table: "WarehouseQueueTransitions");

            migrationBuilder.AddColumn<int>(
                name: "CycleNumber",
                table: "WarehouseQueueTransitions",
                type: "int",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.CreateIndex(
                name: "IX_WarehouseQueueTransitions_Kind_RefKey_CycleNumber_Action",
                table: "WarehouseQueueTransitions",
                columns: new[] { "Kind", "RefKey", "CycleNumber", "Action" },
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_WarehouseQueueTransitions_Milestones",
                table: "WarehouseQueueTransitions",
                sql: "[Kind] IN (0, 1) AND [Action] IN (1, 2) AND [OperationalRevision] >= 0 AND [CycleNumber] >= 1\nAND [UpdatedAtUtc] >= [CreatedAtUtc]\nAND ([PatchRequestedAtUtc] IS NULL OR [PatchRequestedAtUtc] BETWEEN [CreatedAtUtc] AND [UpdatedAtUtc])\nAND ([PatchConfirmedAtUtc] IS NULL OR ([PatchRequestedAtUtc] IS NOT NULL\n    AND [PatchConfirmedAtUtc] BETWEEN [PatchRequestedAtUtc] AND [UpdatedAtUtc]))\nAND ([PostRequestedAtUtc] IS NULL OR ([PatchConfirmedAtUtc] IS NOT NULL\n    AND [PostRequestedAtUtc] BETWEEN [PatchConfirmedAtUtc] AND [UpdatedAtUtc]))\nAND (([PostAcceptedAtUtc] IS NULL AND [PostStatusCode] IS NULL)\n    OR ([PostAcceptedAtUtc] IS NOT NULL AND [PostRequestedAtUtc] IS NOT NULL\n    AND [PostAcceptedAtUtc] BETWEEN [PostRequestedAtUtc] AND [UpdatedAtUtc]\n    AND [PostStatusCode] IS NOT NULL AND [PostStatusCode] BETWEEN 200 AND 299))\nAND (([ConfirmedAtUtc] IS NULL AND [ConfirmedSourceJson] IS NULL)\n    OR ([ConfirmedAtUtc] IS NOT NULL AND [PostAcceptedAtUtc] IS NOT NULL\n    AND [ConfirmedAtUtc] BETWEEN [PostAcceptedAtUtc] AND [UpdatedAtUtc]\n    AND [ConfirmedSourceJson] IS NOT NULL))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_WarehouseQueueTransitions_Kind_RefKey_CycleNumber_Action",
                table: "WarehouseQueueTransitions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_WarehouseQueueTransitions_Milestones",
                table: "WarehouseQueueTransitions");

            migrationBuilder.DropColumn(
                name: "CycleNumber",
                table: "WarehouseQueueTransitions");

            migrationBuilder.CreateIndex(
                name: "IX_WarehouseQueueTransitions_Kind_RefKey_Action",
                table: "WarehouseQueueTransitions",
                columns: new[] { "Kind", "RefKey", "Action" },
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_WarehouseQueueTransitions_Milestones",
                table: "WarehouseQueueTransitions",
                sql: "[Kind] IN (0, 1) AND [Action] IN (1, 2) AND [OperationalRevision] >= 0\nAND [UpdatedAtUtc] >= [CreatedAtUtc]\nAND ([PatchRequestedAtUtc] IS NULL OR [PatchRequestedAtUtc] BETWEEN [CreatedAtUtc] AND [UpdatedAtUtc])\nAND ([PatchConfirmedAtUtc] IS NULL OR ([PatchRequestedAtUtc] IS NOT NULL\n    AND [PatchConfirmedAtUtc] BETWEEN [PatchRequestedAtUtc] AND [UpdatedAtUtc]))\nAND ([PostRequestedAtUtc] IS NULL OR ([PatchConfirmedAtUtc] IS NOT NULL\n    AND [PostRequestedAtUtc] BETWEEN [PatchConfirmedAtUtc] AND [UpdatedAtUtc]))\nAND (([PostAcceptedAtUtc] IS NULL AND [PostStatusCode] IS NULL)\n    OR ([PostAcceptedAtUtc] IS NOT NULL AND [PostRequestedAtUtc] IS NOT NULL\n    AND [PostAcceptedAtUtc] BETWEEN [PostRequestedAtUtc] AND [UpdatedAtUtc]\n    AND [PostStatusCode] IS NOT NULL AND [PostStatusCode] BETWEEN 200 AND 299))\nAND (([ConfirmedAtUtc] IS NULL AND [ConfirmedSourceJson] IS NULL)\n    OR ([ConfirmedAtUtc] IS NOT NULL AND [PostAcceptedAtUtc] IS NOT NULL\n    AND [ConfirmedAtUtc] BETWEEN [PostAcceptedAtUtc] AND [UpdatedAtUtc]\n    AND [ConfirmedSourceJson] IS NOT NULL))");
        }
    }
}
