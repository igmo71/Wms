using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wms.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddOneCNotifications : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "OneCNotifications",
                columns: table => new
                {
                    Resource = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    RefKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FirstPendingAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    LastReceivedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    AvailableAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ClaimId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ReceivedDuringClaim = table.Column<bool>(type: "bit", nullable: false),
                    FailedAttempts = table.Column<int>(type: "int", nullable: false),
                    Failure = table.Column<int>(type: "int", nullable: true),
                    LastErrorAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OneCNotifications", x => new { x.Resource, x.RefKey });
                    table.CheckConstraint("CK_OneCNotifications_Claim", "[FirstPendingAtUtc] <= [LastReceivedAtUtc] AND ([ReceivedDuringClaim] = 0 OR [ClaimId] IS NOT NULL)");
                    table.CheckConstraint("CK_OneCNotifications_Identity", "LEN([Resource]) > 0 AND [RefKey] <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("CK_OneCNotifications_Retry", "([Failure] IS NULL AND [FailedAttempts] = 0 AND [LastErrorAtUtc] IS NULL AND [AvailableAtUtc] IS NOT NULL)\nOR ([Failure] IS NOT NULL AND [FailedAttempts] > 0 AND [LastErrorAtUtc] IS NOT NULL\n    AND (([Failure] IN (0,1,2) AND [AvailableAtUtc] IS NOT NULL)\n        OR ([Failure] = 3 AND [AvailableAtUtc] IS NULL AND [ClaimId] IS NULL)))");
                });

            migrationBuilder.CreateIndex(
                name: "IX_OneCNotifications_AvailableAtUtc_FirstPendingAtUtc",
                table: "OneCNotifications",
                columns: new[] { "AvailableAtUtc", "FirstPendingAtUtc" },
                filter: "[AvailableAtUtc] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OneCNotifications");
        }
    }
}
