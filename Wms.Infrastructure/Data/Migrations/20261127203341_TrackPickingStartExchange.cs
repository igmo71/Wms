using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wms.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class TrackPickingStartExchange : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "StartPatchConfirmedAtUtc",
                table: "PickingAssemblySourceLinks",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "StartPostAcceptedAtUtc",
                table: "PickingAssemblySourceLinks",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "StartPostRequestedAtUtc",
                table: "PickingAssemblySourceLinks",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "StartRequiresReview",
                table: "PickingAssemblySourceLinks",
                type: "bit",
                nullable: false,
                defaultValue: false);

            // An old start PATCH intent cannot establish whether WMS also sent POST.
            migrationBuilder.Sql("""
                EXEC(N'
                    UPDATE [link]
                    SET [StartRequiresReview] = 1,
                        [LastStartError] = LEFT(CONCAT(
                            N''Результат POST неизвестен. Руководителю нужно проверить проведение ордера в 1С.'',
                            CASE WHEN [link].[LastStartError] IS NULL THEN N''''
                                ELSE CONCAT(N'' Предыдущая ошибка: '', [link].[LastStartError]) END), 2000)
                    FROM [PickingAssemblySourceLinks] AS [link]
                    INNER JOIN [PickingAssemblies] AS [assembly] ON [assembly].[Id] = [link].[PickingAssemblyId]
                    WHERE [assembly].[Status] = 1
                        AND [link].[DetachedAtUtc] IS NULL
                        AND [link].[StartPatchRequestedAtUtc] IS NOT NULL
                        AND [link].[StartConfirmedAtUtc] IS NULL;
                ');
                """);

            migrationBuilder.AddCheckConstraint(
                name: "CK_PickingAssemblySourceLinks_StartExchangeChronology",
                table: "PickingAssemblySourceLinks",
                sql: "([StartPatchConfirmedAtUtc] IS NULL OR ([StartPatchRequestedAtUtc] IS NOT NULL\r\n    AND [StartPatchConfirmedAtUtc] >= [StartPatchRequestedAtUtc]))\r\nAND ([StartPostRequestedAtUtc] IS NULL OR ([StartPatchConfirmedAtUtc] IS NOT NULL\r\n    AND [StartPostRequestedAtUtc] >= [StartPatchConfirmedAtUtc]))\r\nAND ([StartPostAcceptedAtUtc] IS NULL OR ([StartPostRequestedAtUtc] IS NOT NULL\r\n    AND [StartPostAcceptedAtUtc] >= [StartPostRequestedAtUtc]))\r\nAND ([StartConfirmedAtUtc] IS NULL OR [StartPostAcceptedAtUtc] IS NULL\r\n    OR [StartConfirmedAtUtc] >= [StartPostAcceptedAtUtc])");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_PickingAssemblySourceLinks_StartExchangeChronology",
                table: "PickingAssemblySourceLinks");

            migrationBuilder.DropColumn(
                name: "StartPatchConfirmedAtUtc",
                table: "PickingAssemblySourceLinks");

            migrationBuilder.DropColumn(
                name: "StartPostAcceptedAtUtc",
                table: "PickingAssemblySourceLinks");

            migrationBuilder.DropColumn(
                name: "StartPostRequestedAtUtc",
                table: "PickingAssemblySourceLinks");

            migrationBuilder.DropColumn(
                name: "StartRequiresReview",
                table: "PickingAssemblySourceLinks");
        }
    }
}
