using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Torii.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddCustomerProjectsEnabled : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ProjectsEnabled",
                table: "Customers",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // Existing customers already used projects: keep the feature on for them.
            migrationBuilder.Sql("UPDATE \"Customers\" SET \"ProjectsEnabled\" = TRUE;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ProjectsEnabled",
                table: "Customers");
        }
    }
}
