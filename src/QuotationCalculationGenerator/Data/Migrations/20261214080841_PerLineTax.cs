using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuotationCalculationGenerator.Data.Migrations
{
    /// <inheritdoc />
    public partial class PerLineTax : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "ChargesTaxRate",
                table: "Quotations",
                type: "TEXT",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "TaxRate",
                table: "QuotationItems",
                type: "TEXT",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "TaxLabel",
                table: "CompanySettings",
                type: "TEXT",
                maxLength: 20,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<decimal>(
                name: "TaxRate",
                table: "CatalogItems",
                type: "TEXT",
                nullable: false,
                defaultValue: 0m);

            // Existing data keeps its totals: every line inherits its quotation's single tax rate,
            // catalog items take the company default rate, and the tax gets a printable name.
            migrationBuilder.Sql(
                "UPDATE QuotationItems SET TaxRate = " +
                "(SELECT q.TaxRate FROM Quotations q WHERE q.Id = QuotationItems.QuotationId);");
            migrationBuilder.Sql(
                "UPDATE CatalogItems SET TaxRate = COALESCE((SELECT s.DefaultTaxRate FROM CompanySettings s LIMIT 1), TaxRate);");
            migrationBuilder.Sql("UPDATE CompanySettings SET TaxLabel = 'SST';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ChargesTaxRate",
                table: "Quotations");

            migrationBuilder.DropColumn(
                name: "TaxRate",
                table: "QuotationItems");

            migrationBuilder.DropColumn(
                name: "TaxLabel",
                table: "CompanySettings");

            migrationBuilder.DropColumn(
                name: "TaxRate",
                table: "CatalogItems");
        }
    }
}
