using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wms.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class TrackPickingReturnExchange : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ReturnPostAcceptedAtUtc",
                table: "PickingAssemblySourceLinks",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ReturnPostRequestedAtUtc",
                table: "PickingAssemblySourceLinks",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ReturnRequiresReview",
                table: "PickingAssemblySourceLinks",
                type: "bit",
                nullable: false,
                defaultValue: false);

            // The old return could send POST after confirming PATCH without recording the POST attempt.
            migrationBuilder.Sql("""
                EXEC(N'
                    UPDATE [link]
                    SET [ReturnRequiresReview] = 1,
                        [LastReturnError] = LEFT(CONCAT(
                            N''Результат POST неизвестен. Руководителю нужно проверить проведение ордера в 1С.'',
                            CASE WHEN [link].[LastReturnError] IS NULL THEN N''''
                                ELSE CONCAT(N'' Предыдущая ошибка: '', [link].[LastReturnError]) END), 2000)
                    FROM [PickingAssemblySourceLinks] AS [link]
                    INNER JOIN [PickingAssemblies] AS [assembly] ON [assembly].[Id] = [link].[PickingAssemblyId]
                    WHERE [assembly].[Status] = 4
                        AND [link].[DetachedAtUtc] IS NULL
                        AND [link].[ReturnPatchConfirmedAtUtc] IS NOT NULL
                        AND [link].[ReturnPostConfirmedAtUtc] IS NULL;
                ');
                """);

            migrationBuilder.AddCheckConstraint(
                name: "CK_PickingAssemblySourceLinks_ReturnExchangeChronology",
                table: "PickingAssemblySourceLinks",
                sql: "([ReturnPostRequestedAtUtc] IS NULL OR ([ReturnPatchConfirmedAtUtc] IS NOT NULL\r\n    AND [ReturnPostRequestedAtUtc] >= [ReturnPatchConfirmedAtUtc]))\r\nAND ([ReturnPostAcceptedAtUtc] IS NULL OR ([ReturnPostRequestedAtUtc] IS NOT NULL\r\n    AND [ReturnPostAcceptedAtUtc] >= [ReturnPostRequestedAtUtc]))\r\nAND ([ReturnPostConfirmedAtUtc] IS NULL OR [ReturnPostAcceptedAtUtc] IS NULL\r\n    OR [ReturnPostConfirmedAtUtc] >= [ReturnPostAcceptedAtUtc])");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_PickingAssemblySourceLinks_ReturnExchangeChronology",
                table: "PickingAssemblySourceLinks");

            migrationBuilder.DropColumn(
                name: "ReturnPostAcceptedAtUtc",
                table: "PickingAssemblySourceLinks");

            migrationBuilder.DropColumn(
                name: "ReturnPostRequestedAtUtc",
                table: "PickingAssemblySourceLinks");

            migrationBuilder.DropColumn(
                name: "ReturnRequiresReview",
                table: "PickingAssemblySourceLinks");
        }
    }
}
