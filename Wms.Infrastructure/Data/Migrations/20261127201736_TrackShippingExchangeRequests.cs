using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wms.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class TrackShippingExchangeRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PatchRequestedAtUtc",
                table: "ShippingExchangeTargets",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PostAcceptedAtUtc",
                table: "ShippingExchangeTargets",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PostRequestedAtUtc",
                table: "ShippingExchangeTargets",
                type: "datetimeoffset",
                nullable: true);

            // The old PatchConfirmed stage did not distinguish a pending POST from a lost POST response.
            migrationBuilder.Sql("""
                UPDATE [ShippingExchangeTargets]
                SET [Stage] = 3,
                    [OperationalRevision] = [OperationalRevision] + 1,
                    [LastError] = LEFT(CONCAT(
                        N'Результат POST неизвестен. Руководителю нужно проверить проведение в 1С и подтвердить безопасность новой попытки.',
                        CASE WHEN [LastError] IS NULL THEN N'' ELSE CONCAT(N' Предыдущая ошибка: ', [LastError]) END),
                        2000)
                WHERE [Stage] = 1;
                """);

            migrationBuilder.AddCheckConstraint(
                name: "CK_ShippingExchangeTargets_RequestChronology",
                table: "ShippingExchangeTargets",
                sql: "([PatchRequestedAtUtc] IS NULL OR ([LastAttemptAtUtc] IS NOT NULL\r\n    AND [PatchRequestedAtUtc] <= [LastAttemptAtUtc]\r\n    AND ([PatchConfirmedAtUtc] IS NULL OR [PatchRequestedAtUtc] <= [PatchConfirmedAtUtc])))\r\nAND ([PostRequestedAtUtc] IS NULL OR ([PatchConfirmedAtUtc] IS NOT NULL\r\n    AND [LastAttemptAtUtc] IS NOT NULL\r\n    AND [PostRequestedAtUtc] BETWEEN [PatchConfirmedAtUtc] AND [LastAttemptAtUtc]))\r\nAND ([PostAcceptedAtUtc] IS NULL OR ([PostRequestedAtUtc] IS NOT NULL\r\n    AND [PostAcceptedAtUtc] BETWEEN [PostRequestedAtUtc] AND [LastAttemptAtUtc]\r\n    AND ([PostConfirmedAtUtc] IS NULL OR [PostAcceptedAtUtc] <= [PostConfirmedAtUtc])))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_ShippingExchangeTargets_RequestChronology",
                table: "ShippingExchangeTargets");

            migrationBuilder.DropColumn(
                name: "PatchRequestedAtUtc",
                table: "ShippingExchangeTargets");

            migrationBuilder.DropColumn(
                name: "PostAcceptedAtUtc",
                table: "ShippingExchangeTargets");

            migrationBuilder.DropColumn(
                name: "PostRequestedAtUtc",
                table: "ShippingExchangeTargets");
        }
    }
}
