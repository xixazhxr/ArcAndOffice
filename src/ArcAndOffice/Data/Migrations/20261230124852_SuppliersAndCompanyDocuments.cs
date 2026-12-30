using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace ArcAndOffice.Data.Migrations
{
    /// <inheritdoc />
    public partial class SuppliersAndCompanyDocuments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DocumentStoragePath",
                table: "CompanySettings",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "FileCategories",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    FolderName = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    IsProtected = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsArchived = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FileCategories", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Suppliers",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CompanyName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    RegistrationNumber = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    ContactPerson = table.Column<string>(type: "TEXT", maxLength: 150, nullable: true),
                    Email = table.Column<string>(type: "TEXT", maxLength: 150, nullable: true),
                    Phone = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    Address = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    TaxId = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Suppliers", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CompanyFiles",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    CategoryId = table.Column<int>(type: "INTEGER", nullable: false),
                    OriginalFileName = table.Column<string>(type: "TEXT", maxLength: 260, nullable: false),
                    StoredFileName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Extension = table.Column<string>(type: "TEXT", maxLength: 10, nullable: false),
                    SizeBytes = table.Column<long>(type: "INTEGER", nullable: false),
                    Sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    UploadedByUserId = table.Column<int>(type: "INTEGER", nullable: true),
                    UploadedByUsername = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    UploadedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    IsArchived = table.Column<bool>(type: "INTEGER", nullable: false),
                    CustomerId = table.Column<int>(type: "INTEGER", nullable: true),
                    SupplierId = table.Column<int>(type: "INTEGER", nullable: true),
                    QuotationId = table.Column<int>(type: "INTEGER", nullable: true),
                    BusinessDocumentId = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CompanyFiles", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CompanyFiles_Customers_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "Customers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_CompanyFiles_Documents_BusinessDocumentId",
                        column: x => x.BusinessDocumentId,
                        principalTable: "Documents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_CompanyFiles_FileCategories_CategoryId",
                        column: x => x.CategoryId,
                        principalTable: "FileCategories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CompanyFiles_Quotations_QuotationId",
                        column: x => x.QuotationId,
                        principalTable: "Quotations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_CompanyFiles_Suppliers_SupplierId",
                        column: x => x.SupplierId,
                        principalTable: "Suppliers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.InsertData(
                table: "FileCategories",
                columns: new[] { "Id", "FolderName", "IsArchived", "IsProtected", "Name", "SortOrder" },
                values: new object[,]
                {
                    { 1, "Invoices", false, false, "Invoices", 1 },
                    { 2, "Quotations", false, false, "Quotations", 2 },
                    { 3, "Tax", false, false, "Tax Documents", 3 },
                    { 4, "Financial", false, false, "Financial Documents", 4 },
                    { 5, "Company", false, false, "Company Registration", 5 },
                    { 6, "Contracts", false, true, "Contracts & Agreements", 6 },
                    { 7, "HR", false, true, "Employee Documents", 7 },
                    { 8, "Projects", false, false, "Project Documents", 8 },
                    { 9, "Important", false, true, "Important Company Documents", 9 },
                    { 10, "Others", false, false, "Others", 10 }
                });

            migrationBuilder.CreateIndex(
                name: "IX_CompanyFiles_BusinessDocumentId",
                table: "CompanyFiles",
                column: "BusinessDocumentId");

            migrationBuilder.CreateIndex(
                name: "IX_CompanyFiles_CategoryId",
                table: "CompanyFiles",
                column: "CategoryId");

            migrationBuilder.CreateIndex(
                name: "IX_CompanyFiles_CustomerId",
                table: "CompanyFiles",
                column: "CustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_CompanyFiles_QuotationId",
                table: "CompanyFiles",
                column: "QuotationId");

            migrationBuilder.CreateIndex(
                name: "IX_CompanyFiles_Sha256",
                table: "CompanyFiles",
                column: "Sha256");

            migrationBuilder.CreateIndex(
                name: "IX_CompanyFiles_SupplierId",
                table: "CompanyFiles",
                column: "SupplierId");

            migrationBuilder.CreateIndex(
                name: "IX_CompanyFiles_UploadedUtc",
                table: "CompanyFiles",
                column: "UploadedUtc");

            migrationBuilder.CreateIndex(
                name: "IX_FileCategories_FolderName",
                table: "FileCategories",
                column: "FolderName",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FileCategories_Name",
                table: "FileCategories",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Suppliers_CompanyName",
                table: "Suppliers",
                column: "CompanyName");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CompanyFiles");

            migrationBuilder.DropTable(
                name: "FileCategories");

            migrationBuilder.DropTable(
                name: "Suppliers");

            migrationBuilder.DropColumn(
                name: "DocumentStoragePath",
                table: "CompanySettings");
        }
    }
}
