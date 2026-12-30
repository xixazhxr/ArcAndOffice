using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ArcAndOffice.Data.Migrations
{
    /// <inheritdoc />
    public partial class UserGuide : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "GuideSeen",
                table: "Users",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            // People who already use the app do not need the first-time guide; only accounts made from now on get it.
            migrationBuilder.Sql("UPDATE Users SET GuideSeen = 1;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "GuideSeen",
                table: "Users");
        }
    }
}
