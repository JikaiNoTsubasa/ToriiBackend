using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Torii.Api.Migrations
{
    /// <summary>
    /// Singpass was removed (AddTenancy) but the users created through it kept
    /// <c>AccountType = 'SINGPASS'</c>, a value the enum no longer has: reading them failed.
    /// They become application accounts; a super admin sets their password to let them sign in.
    /// </summary>
    public partial class ConvertSingpassAccounts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""UPDATE "Users" SET "AccountType" = 'APPLICATION' WHERE "AccountType" = 'SINGPASS';""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Not reversible: the former Singpass accounts are no longer told apart.
        }
    }
}
