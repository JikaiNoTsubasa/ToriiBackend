using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Torii.Api.Migrations
{
    /// <inheritdoc />
    public partial class TenantProjects : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // No data migration (docs/multi-tenant.md): projects were cleared by
            // AddPartiesAndSharedTickets; the global project categories have no tenant to go to.
            migrationBuilder.Sql("""TRUNCATE "ProjectCategories", "Projects" RESTART IDENTITY CASCADE;""");

            migrationBuilder.DropIndex(
                name: "IX_ProjectTasks_Code",
                table: "ProjectTasks");

            migrationBuilder.DropIndex(
                name: "IX_ProjectTasks_TicketId",
                table: "ProjectTasks");

            migrationBuilder.DropIndex(
                name: "IX_Projects_Code",
                table: "Projects");

            migrationBuilder.DropIndex(
                name: "IX_ProjectCategories_Name",
                table: "ProjectCategories");

            migrationBuilder.DropColumn(
                name: "ProjectsEnabled",
                table: "Parties");

            migrationBuilder.DropSequence(
                name: "ProjectCodes");

            migrationBuilder.DropSequence(
                name: "TaskCodes");

            migrationBuilder.AddColumn<long>(
                name: "TenantId",
                table: "TimeEntries",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "TenantId",
                table: "TaskFolders",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "TenantId",
                table: "TaskFiles",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "TenantId",
                table: "TaskComments",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "TenantId",
                table: "TaskCategories",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "TenantId",
                table: "TaskActivities",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AlterColumn<string>(
                name: "Code",
                table: "ProjectTasks",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(16)",
                oldMaxLength: 16,
                oldDefaultValueSql: "next_task_code()");

            migrationBuilder.AddColumn<long>(
                name: "TenantId",
                table: "ProjectTasks",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AlterColumn<long>(
                name: "CustomerId",
                table: "Projects",
                type: "bigint",
                nullable: true,
                oldClrType: typeof(long),
                oldType: "bigint");

            migrationBuilder.AlterColumn<string>(
                name: "Code",
                table: "Projects",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(16)",
                oldMaxLength: 16,
                oldDefaultValueSql: "next_project_code()");

            migrationBuilder.AddColumn<long>(
                name: "TenantId",
                table: "Projects",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "TenantId",
                table: "ProjectCategories",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.CreateIndex(
                name: "IX_TimeEntries_TenantId",
                table: "TimeEntries",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_TaskFolders_TenantId",
                table: "TaskFolders",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_TaskFiles_TenantId",
                table: "TaskFiles",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_TaskComments_TenantId",
                table: "TaskComments",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_TaskCategories_TenantId",
                table: "TaskCategories",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_TaskActivities_TenantId",
                table: "TaskActivities",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_ProjectTasks_TenantId_Code",
                table: "ProjectTasks",
                columns: new[] { "TenantId", "Code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProjectTasks_TenantId_TicketId",
                table: "ProjectTasks",
                columns: new[] { "TenantId", "TicketId" },
                unique: true,
                filter: "\"TicketId\" IS NOT NULL AND \"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_ProjectTasks_TicketId",
                table: "ProjectTasks",
                column: "TicketId");

            migrationBuilder.CreateIndex(
                name: "IX_Projects_TenantId_Code",
                table: "Projects",
                columns: new[] { "TenantId", "Code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProjectCategories_TenantId_Name",
                table: "ProjectCategories",
                columns: new[] { "TenantId", "Name" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.AddForeignKey(
                name: "FK_ProjectCategories_Tenants_TenantId",
                table: "ProjectCategories",
                column: "TenantId",
                principalTable: "Tenants",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Projects_Tenants_TenantId",
                table: "Projects",
                column: "TenantId",
                principalTable: "Tenants",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_ProjectTasks_Tenants_TenantId",
                table: "ProjectTasks",
                column: "TenantId",
                principalTable: "Tenants",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_TaskActivities_Tenants_TenantId",
                table: "TaskActivities",
                column: "TenantId",
                principalTable: "Tenants",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_TaskCategories_Tenants_TenantId",
                table: "TaskCategories",
                column: "TenantId",
                principalTable: "Tenants",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_TaskComments_Tenants_TenantId",
                table: "TaskComments",
                column: "TenantId",
                principalTable: "Tenants",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_TaskFiles_Tenants_TenantId",
                table: "TaskFiles",
                column: "TenantId",
                principalTable: "Tenants",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_TaskFolders_Tenants_TenantId",
                table: "TaskFolders",
                column: "TenantId",
                principalTable: "Tenants",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_TimeEntries_Tenants_TenantId",
                table: "TimeEntries",
                column: "TenantId",
                principalTable: "Tenants",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            // The global codes are gone (column defaults and sequences dropped above).
            migrationBuilder.Sql("""
                DROP FUNCTION next_project_code();
                DROP FUNCTION next_task_code();
                """);

            // Per-tenant codes (R39): "PRJ" / "TA" + a counter per tenant that never restarts
            // (year 0), 6 digits and more without truncation. Set before insert; EF reads them back.
            migrationBuilder.Sql("""
                CREATE FUNCTION set_tenant_project_code() RETURNS trigger
                LANGUAGE plpgsql AS $$
                DECLARE
                    n bigint := next_tenant_value(NEW."TenantId", 'PROJECT', 0);
                BEGIN
                    NEW."Code" := 'PRJ' || lpad(n::text, greatest(6, length(n::text)), '0');
                    RETURN NEW;
                END;
                $$;

                CREATE TRIGGER "TR_Projects_Code"
                    BEFORE INSERT ON "Projects"
                    FOR EACH ROW EXECUTE FUNCTION set_tenant_project_code();

                CREATE FUNCTION set_tenant_task_code() RETURNS trigger
                LANGUAGE plpgsql AS $$
                DECLARE
                    n bigint := next_tenant_value(NEW."TenantId", 'TASK', 0);
                BEGIN
                    NEW."Code" := 'TA' || lpad(n::text, greatest(6, length(n::text)), '0');
                    RETURN NEW;
                END;
                $$;

                CREATE TRIGGER "TR_ProjectTasks_Code"
                    BEFORE INSERT ON "ProjectTasks"
                    FOR EACH ROW EXECUTE FUNCTION set_tenant_task_code();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER "TR_ProjectTasks_Code" ON "ProjectTasks";
                DROP FUNCTION set_tenant_task_code();
                DROP TRIGGER "TR_Projects_Code" ON "Projects";
                DROP FUNCTION set_tenant_project_code();
                """);

            // Back to global codes and categories: per-tenant data cannot be mapped back.
            migrationBuilder.Sql("""TRUNCATE "ProjectCategories", "Projects" RESTART IDENTITY CASCADE;""");

            migrationBuilder.DropForeignKey(
                name: "FK_ProjectCategories_Tenants_TenantId",
                table: "ProjectCategories");

            migrationBuilder.DropForeignKey(
                name: "FK_Projects_Tenants_TenantId",
                table: "Projects");

            migrationBuilder.DropForeignKey(
                name: "FK_ProjectTasks_Tenants_TenantId",
                table: "ProjectTasks");

            migrationBuilder.DropForeignKey(
                name: "FK_TaskActivities_Tenants_TenantId",
                table: "TaskActivities");

            migrationBuilder.DropForeignKey(
                name: "FK_TaskCategories_Tenants_TenantId",
                table: "TaskCategories");

            migrationBuilder.DropForeignKey(
                name: "FK_TaskComments_Tenants_TenantId",
                table: "TaskComments");

            migrationBuilder.DropForeignKey(
                name: "FK_TaskFiles_Tenants_TenantId",
                table: "TaskFiles");

            migrationBuilder.DropForeignKey(
                name: "FK_TaskFolders_Tenants_TenantId",
                table: "TaskFolders");

            migrationBuilder.DropForeignKey(
                name: "FK_TimeEntries_Tenants_TenantId",
                table: "TimeEntries");

            migrationBuilder.DropIndex(
                name: "IX_TimeEntries_TenantId",
                table: "TimeEntries");

            migrationBuilder.DropIndex(
                name: "IX_TaskFolders_TenantId",
                table: "TaskFolders");

            migrationBuilder.DropIndex(
                name: "IX_TaskFiles_TenantId",
                table: "TaskFiles");

            migrationBuilder.DropIndex(
                name: "IX_TaskComments_TenantId",
                table: "TaskComments");

            migrationBuilder.DropIndex(
                name: "IX_TaskCategories_TenantId",
                table: "TaskCategories");

            migrationBuilder.DropIndex(
                name: "IX_TaskActivities_TenantId",
                table: "TaskActivities");

            migrationBuilder.DropIndex(
                name: "IX_ProjectTasks_TenantId_Code",
                table: "ProjectTasks");

            migrationBuilder.DropIndex(
                name: "IX_ProjectTasks_TenantId_TicketId",
                table: "ProjectTasks");

            migrationBuilder.DropIndex(
                name: "IX_ProjectTasks_TicketId",
                table: "ProjectTasks");

            migrationBuilder.DropIndex(
                name: "IX_Projects_TenantId_Code",
                table: "Projects");

            migrationBuilder.DropIndex(
                name: "IX_ProjectCategories_TenantId_Name",
                table: "ProjectCategories");

            migrationBuilder.DropColumn(
                name: "TenantId",
                table: "TimeEntries");

            migrationBuilder.DropColumn(
                name: "TenantId",
                table: "TaskFolders");

            migrationBuilder.DropColumn(
                name: "TenantId",
                table: "TaskFiles");

            migrationBuilder.DropColumn(
                name: "TenantId",
                table: "TaskComments");

            migrationBuilder.DropColumn(
                name: "TenantId",
                table: "TaskCategories");

            migrationBuilder.DropColumn(
                name: "TenantId",
                table: "TaskActivities");

            migrationBuilder.DropColumn(
                name: "TenantId",
                table: "ProjectTasks");

            migrationBuilder.DropColumn(
                name: "TenantId",
                table: "Projects");

            migrationBuilder.DropColumn(
                name: "TenantId",
                table: "ProjectCategories");

            migrationBuilder.CreateSequence(
                name: "ProjectCodes");

            migrationBuilder.CreateSequence(
                name: "TaskCodes");

            // Same functions as the AddProjects / AddProjectTasks migrations (column defaults below).
            migrationBuilder.Sql("""
                CREATE FUNCTION next_project_code() RETURNS text
                LANGUAGE sql VOLATILE AS $$
                    SELECT 'PRJ' || lpad(n::text, greatest(6, length(n::text)), '0')
                    FROM (SELECT nextval('"ProjectCodes"') AS n) AS s
                $$;

                CREATE FUNCTION next_task_code() RETURNS text
                LANGUAGE sql VOLATILE AS $$
                    SELECT 'TA' || lpad(n::text, greatest(6, length(n::text)), '0')
                    FROM (SELECT nextval('"TaskCodes"') AS n) AS s
                $$;
                """);

            migrationBuilder.AlterColumn<string>(
                name: "Code",
                table: "ProjectTasks",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValueSql: "next_task_code()",
                oldClrType: typeof(string),
                oldType: "character varying(16)",
                oldMaxLength: 16);

            migrationBuilder.AlterColumn<long>(
                name: "CustomerId",
                table: "Projects",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "Code",
                table: "Projects",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValueSql: "next_project_code()",
                oldClrType: typeof(string),
                oldType: "character varying(16)",
                oldMaxLength: 16);

            migrationBuilder.AddColumn<bool>(
                name: "ProjectsEnabled",
                table: "Parties",
                type: "boolean",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProjectTasks_Code",
                table: "ProjectTasks",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProjectTasks_TicketId",
                table: "ProjectTasks",
                column: "TicketId",
                unique: true,
                filter: "\"TicketId\" IS NOT NULL AND \"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_Projects_Code",
                table: "Projects",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProjectCategories_Name",
                table: "ProjectCategories",
                column: "Name",
                unique: true,
                filter: "\"IsDeleted\" = false");
        }
    }
}
