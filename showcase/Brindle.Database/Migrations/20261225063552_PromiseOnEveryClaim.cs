using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Brindle.Database.Migrations;

/// <inheritdoc />
public partial class _20261225063552_PromiseOnEveryClaim : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // begin-snippet: brindleBackfill
        // A closed claim had no promise date. Each gets the one its last stage ran to, 28 days from
        // being lodged, which is what a claim closed from now on keeps. It runs before the column
        // stops taking nulls, and in place of the default the scaffolder offered: year 1 would have
        // sorted every closed claim to the top of a board ordered by this column.
        migrationBuilder.Sql(
            """
            UPDATE [Claims]
            SET [DueAt] = DATEADD(day, 28, [LodgedAt])
            WHERE [DueAt] IS NULL;
            """);

        migrationBuilder.AlterColumn<DateTimeOffset>(
            name: "DueAt",
            table: "Claims",
            type: "datetimeoffset",
            nullable: false,
            oldClrType: typeof(DateTimeOffset),
            oldType: "datetimeoffset",
            oldNullable: true);
        // end-snippet

        migrationBuilder.CreateIndex(
            name: "IX_Claims_DueAt_Id",
            table: "Claims",
            columns: new[] { "DueAt", "Id" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Claims_DueAt_Id",
            table: "Claims");

        migrationBuilder.AlterColumn<DateTimeOffset>(
            name: "DueAt",
            table: "Claims",
            type: "datetimeoffset",
            nullable: true,
            oldClrType: typeof(DateTimeOffset),
            oldType: "datetimeoffset");

        // Lodged, assessing and approved are the stages still being worked.
        migrationBuilder.Sql(
            """
            UPDATE [Claims]
            SET [DueAt] = NULL
            WHERE [Status] NOT IN (0, 1, 2);
            """);
    }
}
