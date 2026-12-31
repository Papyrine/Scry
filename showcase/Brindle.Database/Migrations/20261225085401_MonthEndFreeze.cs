using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Brindle.Database.Migrations;

/// <inheritdoc />
public partial class _20261225085401_MonthEndFreeze : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "DeskFreezes",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false),
                Reason = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                StartedBy = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                StartedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DeskFreezes", x => x.Id);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "DeskFreezes");
    }
}
