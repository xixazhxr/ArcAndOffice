using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuotationCalculationGenerator.Data.Migrations
{
    /// <inheritdoc />
    public partial class SetCurrencyToRinggit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Switch existing databases from the old "$" default to Malaysian Ringgit.
            migrationBuilder.Sql("UPDATE CompanySettings SET CurrencySymbol = 'RM' WHERE CurrencySymbol = '$' OR CurrencySymbol IS NULL OR CurrencySymbol = '';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("UPDATE CompanySettings SET CurrencySymbol = '$' WHERE CurrencySymbol = 'RM';");
        }
    }
}
