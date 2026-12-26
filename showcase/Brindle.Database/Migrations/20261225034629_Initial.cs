using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Brindle.Database.Migrations;

/// <inheritdoc />
public partial class _20261225034629_Initial : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "CoverTypes",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Code = table.Column<string>(type: "nvarchar(12)", maxLength: 12, nullable: false),
                Name = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: false),
                DefaultExcess = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                Retired = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CoverTypes", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Policyholders",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Login = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                Name = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                DateOfBirth = table.Column<DateOnly>(type: "date", nullable: false),
                Email = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                Phone = table.Column<string>(type: "nvarchar(24)", maxLength: 24, nullable: false),
                NationalId = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                BankAccount = table.Column<string>(type: "nvarchar(34)", maxLength: 34, nullable: false),
                Address_Line1 = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                Address_Postcode = table.Column<string>(type: "nvarchar(12)", maxLength: 12, nullable: false),
                Address_Town = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Policyholders", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Regions",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Code = table.Column<string>(type: "nvarchar(8)", maxLength: 8, nullable: false),
                Name = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Regions", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Policies",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Number = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                PolicyholderId = table.Column<int>(type: "int", nullable: false),
                CoverTypeId = table.Column<int>(type: "int", nullable: false),
                SumInsured = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                Excess = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                StartsOn = table.Column<DateOnly>(type: "date", nullable: false),
                EndsOn = table.Column<DateOnly>(type: "date", nullable: false),
                Status = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Policies", x => x.Id);
                table.ForeignKey(
                    name: "FK_Policies_CoverTypes_CoverTypeId",
                    column: x => x.CoverTypeId,
                    principalTable: "CoverTypes",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_Policies_Policyholders_PolicyholderId",
                    column: x => x.PolicyholderId,
                    principalTable: "Policyholders",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "Staff",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Login = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                Name = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                Email = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                Role = table.Column<int>(type: "int", nullable: false),
                RegionId = table.Column<int>(type: "int", nullable: false),
                AuthorityLimit = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                Active = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Staff", x => x.Id);
                table.ForeignKey(
                    name: "FK_Staff_Regions_RegionId",
                    column: x => x.RegionId,
                    principalTable: "Regions",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "Suppliers",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Login = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                Name = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                Trade = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                RegionId = table.Column<int>(type: "int", nullable: false),
                Preferred = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Suppliers", x => x.Id);
                table.ForeignKey(
                    name: "FK_Suppliers_Regions_RegionId",
                    column: x => x.RegionId,
                    principalTable: "Regions",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "Claims",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Number = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                PolicyId = table.Column<int>(type: "int", nullable: false),
                RegionId = table.Column<int>(type: "int", nullable: false),
                AdjusterId = table.Column<int>(type: "int", nullable: true),
                Status = table.Column<int>(type: "int", nullable: false),
                LossType = table.Column<int>(type: "int", nullable: false),
                LossDate = table.Column<DateOnly>(type: "date", nullable: false),
                LodgedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                DueAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                Summary = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                ClaimedAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                Reserve = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                FraudScore = table.Column<int>(type: "int", nullable: false),
                Archived = table.Column<bool>(type: "bit", nullable: false),
                Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Claims", x => x.Id);
                table.ForeignKey(
                    name: "FK_Claims_Policies_PolicyId",
                    column: x => x.PolicyId,
                    principalTable: "Policies",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_Claims_Regions_RegionId",
                    column: x => x.RegionId,
                    principalTable: "Regions",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_Claims_Staff_AdjusterId",
                    column: x => x.AdjusterId,
                    principalTable: "Staff",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "Delegations",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                StaffMemberId = table.Column<int>(type: "int", nullable: false),
                RegionId = table.Column<int>(type: "int", nullable: false),
                From = table.Column<DateOnly>(type: "date", nullable: false),
                Until = table.Column<DateOnly>(type: "date", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Delegations", x => x.Id);
                table.ForeignKey(
                    name: "FK_Delegations_Regions_RegionId",
                    column: x => x.RegionId,
                    principalTable: "Regions",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_Delegations_Staff_StaffMemberId",
                    column: x => x.StaffMemberId,
                    principalTable: "Staff",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "ClaimDocuments",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                ClaimId = table.Column<int>(type: "int", nullable: false),
                FileName = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                Kind = table.Column<int>(type: "int", nullable: false),
                ContentType = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                Size = table.Column<long>(type: "bigint", nullable: false),
                UploadedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                Content = table.Column<byte[]>(type: "varbinary(max)", nullable: true),
                Thumbnail = table.Column<byte[]>(type: "varbinary(max)", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ClaimDocuments", x => x.Id);
                table.ForeignKey(
                    name: "FK_ClaimDocuments_Claims_ClaimId",
                    column: x => x.ClaimId,
                    principalTable: "Claims",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "ClaimNotes",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                ClaimId = table.Column<int>(type: "int", nullable: false),
                AuthorId = table.Column<int>(type: "int", nullable: false),
                WrittenAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                Text = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                Privileged = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ClaimNotes", x => x.Id);
                table.ForeignKey(
                    name: "FK_ClaimNotes_Claims_ClaimId",
                    column: x => x.ClaimId,
                    principalTable: "Claims",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_ClaimNotes_Staff_AuthorId",
                    column: x => x.AuthorId,
                    principalTable: "Staff",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "Parties",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                ClaimId = table.Column<int>(type: "int", nullable: false),
                Name = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                Phone = table.Column<string>(type: "nvarchar(24)", maxLength: 24, nullable: true),
                Discriminator = table.Column<string>(type: "nvarchar(13)", maxLength: 13, nullable: false),
                Relationship = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                Insurer = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: true),
                VehicleRegistration = table.Column<string>(type: "nvarchar(12)", maxLength: 12, nullable: true),
                Statement = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Parties", x => x.Id);
                table.ForeignKey(
                    name: "FK_Parties_Claims_ClaimId",
                    column: x => x.ClaimId,
                    principalTable: "Claims",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "Payments",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                ClaimId = table.Column<int>(type: "int", nullable: false),
                Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                Payee = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                Status = table.Column<int>(type: "int", nullable: false),
                ApprovedById = table.Column<int>(type: "int", nullable: true),
                ProposedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                IssuedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                Reference = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Payments", x => x.Id);
                table.ForeignKey(
                    name: "FK_Payments_Claims_ClaimId",
                    column: x => x.ClaimId,
                    principalTable: "Claims",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_Payments_Staff_ApprovedById",
                    column: x => x.ApprovedById,
                    principalTable: "Staff",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "RepairJobs",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                ClaimId = table.Column<int>(type: "int", nullable: false),
                SupplierId = table.Column<int>(type: "int", nullable: false),
                Scope = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                Status = table.Column<int>(type: "int", nullable: false),
                Quote = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                BookedFor = table.Column<DateOnly>(type: "date", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_RepairJobs", x => x.Id);
                table.ForeignKey(
                    name: "FK_RepairJobs_Claims_ClaimId",
                    column: x => x.ClaimId,
                    principalTable: "Claims",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_RepairJobs_Suppliers_SupplierId",
                    column: x => x.SupplierId,
                    principalTable: "Suppliers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_ClaimDocuments_ClaimId_UploadedAt",
            table: "ClaimDocuments",
            columns: new[] { "ClaimId", "UploadedAt" });

        migrationBuilder.CreateIndex(
            name: "IX_ClaimNotes_AuthorId",
            table: "ClaimNotes",
            column: "AuthorId");

        migrationBuilder.CreateIndex(
            name: "IX_ClaimNotes_ClaimId_WrittenAt",
            table: "ClaimNotes",
            columns: new[] { "ClaimId", "WrittenAt" });

        migrationBuilder.CreateIndex(
            name: "IX_Claims_AdjusterId_Status",
            table: "Claims",
            columns: new[] { "AdjusterId", "Status" });

        migrationBuilder.CreateIndex(
            name: "IX_Claims_LodgedAt_Id",
            table: "Claims",
            columns: new[] { "LodgedAt", "Id" },
            descending: new bool[0]);

        migrationBuilder.CreateIndex(
            name: "IX_Claims_Number",
            table: "Claims",
            column: "Number",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Claims_PolicyId",
            table: "Claims",
            column: "PolicyId");

        migrationBuilder.CreateIndex(
            name: "IX_Claims_RegionId_Status_DueAt_Id",
            table: "Claims",
            columns: new[] { "RegionId", "Status", "DueAt", "Id" });

        migrationBuilder.CreateIndex(
            name: "IX_CoverTypes_Code",
            table: "CoverTypes",
            column: "Code",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Delegations_RegionId",
            table: "Delegations",
            column: "RegionId");

        migrationBuilder.CreateIndex(
            name: "IX_Delegations_StaffMemberId_RegionId",
            table: "Delegations",
            columns: new[] { "StaffMemberId", "RegionId" });

        migrationBuilder.CreateIndex(
            name: "IX_Parties_ClaimId",
            table: "Parties",
            column: "ClaimId");

        migrationBuilder.CreateIndex(
            name: "IX_Payments_ApprovedById",
            table: "Payments",
            column: "ApprovedById");

        migrationBuilder.CreateIndex(
            name: "IX_Payments_ClaimId_ProposedAt",
            table: "Payments",
            columns: new[] { "ClaimId", "ProposedAt" });

        migrationBuilder.CreateIndex(
            name: "IX_Payments_Status",
            table: "Payments",
            column: "Status");

        migrationBuilder.CreateIndex(
            name: "IX_Policies_CoverTypeId",
            table: "Policies",
            column: "CoverTypeId");

        migrationBuilder.CreateIndex(
            name: "IX_Policies_Number",
            table: "Policies",
            column: "Number",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Policies_PolicyholderId",
            table: "Policies",
            column: "PolicyholderId");

        migrationBuilder.CreateIndex(
            name: "IX_Policyholders_Login",
            table: "Policyholders",
            column: "Login",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Policyholders_NationalId",
            table: "Policyholders",
            column: "NationalId");

        migrationBuilder.CreateIndex(
            name: "IX_Regions_Code",
            table: "Regions",
            column: "Code",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_RepairJobs_ClaimId",
            table: "RepairJobs",
            column: "ClaimId");

        migrationBuilder.CreateIndex(
            name: "IX_RepairJobs_SupplierId_Status",
            table: "RepairJobs",
            columns: new[] { "SupplierId", "Status" });

        migrationBuilder.CreateIndex(
            name: "IX_Staff_Login",
            table: "Staff",
            column: "Login",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Staff_RegionId",
            table: "Staff",
            column: "RegionId");

        migrationBuilder.CreateIndex(
            name: "IX_Suppliers_Login",
            table: "Suppliers",
            column: "Login",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Suppliers_RegionId",
            table: "Suppliers",
            column: "RegionId");

        // Written by hand: the model maps RegionWorkload with ToView, which tells the scaffolder to
        // leave the object to the migration. Open means lodged, assessing or approved (0, 1, 2).
        migrationBuilder.Sql(
            """
            CREATE VIEW [RegionWorkload] AS
            SELECT
                r.[Name] AS [Region],
                ISNULL(COUNT(c.[Id]), 0) AS [Open],
                ISNULL(SUM(CASE WHEN c.[Id] IS NOT NULL AND c.[AdjusterId] IS NULL THEN 1 ELSE 0 END), 0) AS [Unassigned],
                ISNULL(SUM(CASE WHEN c.[DueAt] < SYSDATETIMEOFFSET() THEN 1 ELSE 0 END), 0) AS [Overdue],
                ISNULL(CAST(SUM(c.[Reserve]) AS decimal(18, 2)), 0) AS [Reserve]
            FROM [Regions] r
            LEFT JOIN [Claims] c
                ON c.[RegionId] = r.[Id]
                AND c.[Archived] = 0
                AND c.[Status] IN (0, 1, 2)
            GROUP BY r.[Name]
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP VIEW [RegionWorkload]");

        migrationBuilder.DropTable(
            name: "ClaimDocuments");

        migrationBuilder.DropTable(
            name: "ClaimNotes");

        migrationBuilder.DropTable(
            name: "Delegations");

        migrationBuilder.DropTable(
            name: "Parties");

        migrationBuilder.DropTable(
            name: "Payments");

        migrationBuilder.DropTable(
            name: "RepairJobs");

        migrationBuilder.DropTable(
            name: "Claims");

        migrationBuilder.DropTable(
            name: "Suppliers");

        migrationBuilder.DropTable(
            name: "Policies");

        migrationBuilder.DropTable(
            name: "Staff");

        migrationBuilder.DropTable(
            name: "CoverTypes");

        migrationBuilder.DropTable(
            name: "Policyholders");

        migrationBuilder.DropTable(
            name: "Regions");
    }
}
