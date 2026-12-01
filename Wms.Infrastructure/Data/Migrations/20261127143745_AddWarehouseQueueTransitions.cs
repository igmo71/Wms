using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wms.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddWarehouseQueueTransitions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "WarehouseQueueTransitionId",
                table: "WarehouseAuditEvents",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "WarehouseQueueTransitions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    RefKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WarehouseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Action = table.Column<int>(type: "int", nullable: false),
                    SessionUserId = table.Column<string>(type: "nvarchar(36)", maxLength: 36, nullable: false),
                    OperatorUserId = table.Column<string>(type: "nvarchar(36)", maxLength: 36, nullable: false),
                    RequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequestHash = table.Column<string>(type: "nchar(64)", fixedLength: true, maxLength: 64, nullable: false),
                    ReviewedSourceJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    TargetJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Stage = table.Column<int>(type: "int", nullable: false),
                    OperationalRevision = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    PatchRequestedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    PatchConfirmedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    PostRequestedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    PostAcceptedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    PostStatusCode = table.Column<int>(type: "int", nullable: true),
                    ConfirmedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ConfirmedSourceJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    LastError = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WarehouseQueueTransitions", x => x.Id);
                    table.CheckConstraint("CK_WarehouseQueueTransitions_Milestones", "[Kind] IN (0, 1) AND [Action] IN (1, 2) AND [OperationalRevision] >= 0\nAND [UpdatedAtUtc] >= [CreatedAtUtc]\nAND ([PatchRequestedAtUtc] IS NULL OR [PatchRequestedAtUtc] BETWEEN [CreatedAtUtc] AND [UpdatedAtUtc])\nAND ([PatchConfirmedAtUtc] IS NULL OR ([PatchRequestedAtUtc] IS NOT NULL\n    AND [PatchConfirmedAtUtc] BETWEEN [PatchRequestedAtUtc] AND [UpdatedAtUtc]))\nAND ([PostRequestedAtUtc] IS NULL OR ([PatchConfirmedAtUtc] IS NOT NULL\n    AND [PostRequestedAtUtc] BETWEEN [PatchConfirmedAtUtc] AND [UpdatedAtUtc]))\nAND (([PostAcceptedAtUtc] IS NULL AND [PostStatusCode] IS NULL)\n    OR ([PostAcceptedAtUtc] IS NOT NULL AND [PostRequestedAtUtc] IS NOT NULL\n    AND [PostAcceptedAtUtc] BETWEEN [PostRequestedAtUtc] AND [UpdatedAtUtc]\n    AND [PostStatusCode] IS NOT NULL AND [PostStatusCode] BETWEEN 200 AND 299))\nAND (([ConfirmedAtUtc] IS NULL AND [ConfirmedSourceJson] IS NULL)\n    OR ([ConfirmedAtUtc] IS NOT NULL AND [PostAcceptedAtUtc] IS NOT NULL\n    AND [ConfirmedAtUtc] BETWEEN [PostAcceptedAtUtc] AND [UpdatedAtUtc]\n    AND [ConfirmedSourceJson] IS NOT NULL))");
                    table.CheckConstraint("CK_WarehouseQueueTransitions_Stage", "([Stage] = 1 AND [PatchRequestedAtUtc] IS NULL)\nOR ([Stage] = 2 AND [PatchRequestedAtUtc] IS NOT NULL AND [PatchConfirmedAtUtc] IS NULL)\nOR ([Stage] = 3 AND [PatchConfirmedAtUtc] IS NOT NULL AND [PostRequestedAtUtc] IS NULL)\nOR ([Stage] = 4 AND [PostRequestedAtUtc] IS NOT NULL AND [PostAcceptedAtUtc] IS NULL)\nOR ([Stage] = 5 AND [PostAcceptedAtUtc] IS NOT NULL AND [ConfirmedAtUtc] IS NULL)\nOR ([Stage] = 6 AND [ConfirmedAtUtc] IS NOT NULL AND [LastError] IS NULL)\nOR ([Stage] = 7 AND [ConfirmedAtUtc] IS NULL AND [LastError] IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_WarehouseQueueTransitions_Warehouses_WarehouseId",
                        column: x => x.WarehouseId,
                        principalTable: "Warehouses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_WarehouseAuditEvents_WarehouseQueueTransitionId_OccurredAtUtc",
                table: "WarehouseAuditEvents",
                columns: new[] { "WarehouseQueueTransitionId", "OccurredAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_WarehouseQueueTransitions_Kind_RefKey",
                table: "WarehouseQueueTransitions",
                columns: new[] { "Kind", "RefKey" },
                unique: true,
                filter: "[ConfirmedAtUtc] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_WarehouseQueueTransitions_Kind_RefKey_Action",
                table: "WarehouseQueueTransitions",
                columns: new[] { "Kind", "RefKey", "Action" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WarehouseQueueTransitions_SessionUserId_Action_RequestId",
                table: "WarehouseQueueTransitions",
                columns: new[] { "SessionUserId", "Action", "RequestId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WarehouseQueueTransitions_WarehouseId",
                table: "WarehouseQueueTransitions",
                column: "WarehouseId");

            migrationBuilder.AddForeignKey(
                name: "FK_WarehouseAuditEvents_WarehouseQueueTransitions_WarehouseQueueTransitionId",
                table: "WarehouseAuditEvents",
                column: "WarehouseQueueTransitionId",
                principalTable: "WarehouseQueueTransitions",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_WarehouseAuditEvents_WarehouseQueueTransitions_WarehouseQueueTransitionId",
                table: "WarehouseAuditEvents");

            migrationBuilder.DropTable(
                name: "WarehouseQueueTransitions");

            migrationBuilder.DropIndex(
                name: "IX_WarehouseAuditEvents_WarehouseQueueTransitionId_OccurredAtUtc",
                table: "WarehouseAuditEvents");

            migrationBuilder.DropColumn(
                name: "WarehouseQueueTransitionId",
                table: "WarehouseAuditEvents");
        }
    }
}
