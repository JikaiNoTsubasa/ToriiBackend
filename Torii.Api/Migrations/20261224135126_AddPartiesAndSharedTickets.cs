using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Torii.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddPartiesAndSharedTickets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // No data migration (docs/multi-tenant.md): tickets become shared with per-tenant
            // numbers, customers become tenant parties and projects lose their global customers,
            // so the business data is cleared first. Accounts, tenants and categories are kept.
            migrationBuilder.Sql("""
                TRUNCATE "Tickets", "TicketEdges", "Customers", "InboundMailboxes", "Notifications",
                         "Projects", "StoredFiles"
                RESTART IDENTITY CASCADE;
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_ChannelParticipants_Customers_CustomerId",
                table: "ChannelParticipants");

            migrationBuilder.DropForeignKey(
                name: "FK_InboundEmails_Tickets_TicketNumber",
                table: "InboundEmails");

            migrationBuilder.DropForeignKey(
                name: "FK_InboundMailboxes_Customers_DefaultSourceCustomerId",
                table: "InboundMailboxes");

            migrationBuilder.DropForeignKey(
                name: "FK_InboundMailboxes_Customers_TargetCustomerId",
                table: "InboundMailboxes");

            migrationBuilder.DropForeignKey(
                name: "FK_Notifications_Tickets_TicketNumber",
                table: "Notifications");

            migrationBuilder.DropForeignKey(
                name: "FK_Projects_Customers_CustomerId",
                table: "Projects");

            migrationBuilder.DropForeignKey(
                name: "FK_ProjectTasks_Tickets_TicketNumber",
                table: "ProjectTasks");

            migrationBuilder.DropForeignKey(
                name: "FK_TicketChannels_Tickets_TicketNumber",
                table: "TicketChannels");

            migrationBuilder.DropForeignKey(
                name: "FK_TicketEdges_Customers_SourceCustomerId",
                table: "TicketEdges");

            migrationBuilder.DropForeignKey(
                name: "FK_TicketEdges_Customers_TargetCustomerId",
                table: "TicketEdges");

            migrationBuilder.DropTable(
                name: "CustomerMembers");

            migrationBuilder.DropPrimaryKey(
                name: "PK_Tickets",
                table: "Tickets");

            migrationBuilder.DropCheckConstraint(
                name: "CK_TicketEdges_DifferentCustomers",
                table: "TicketEdges");

            migrationBuilder.DropIndex(
                name: "IX_TicketChannels_TicketNumber",
                table: "TicketChannels");

            migrationBuilder.DropIndex(
                name: "IX_ProjectTasks_TicketNumber",
                table: "ProjectTasks");

            migrationBuilder.DropIndex(
                name: "IX_Notifications_TicketNumber",
                table: "Notifications");

            migrationBuilder.DropIndex(
                name: "IX_Notifications_UserId_ReadAt_CreatedAt",
                table: "Notifications");

            migrationBuilder.DropIndex(
                name: "IX_InboundEmails_TicketNumber",
                table: "InboundEmails");

            migrationBuilder.DropPrimaryKey(
                name: "PK_Customers",
                table: "Customers");

            migrationBuilder.DropColumn(
                name: "Number",
                table: "Tickets");

            migrationBuilder.DropColumn(
                name: "TicketNumber",
                table: "TicketChannels");

            migrationBuilder.DropColumn(
                name: "TicketNumber",
                table: "ProjectTasks");

            migrationBuilder.DropColumn(
                name: "TicketNumber",
                table: "Notifications");

            migrationBuilder.DropColumn(
                name: "TicketNumber",
                table: "InboundEmails");

            migrationBuilder.DropSequence(
                name: "TicketNumbers");

            migrationBuilder.RenameTable(
                name: "Customers",
                newName: "Parties");

            migrationBuilder.RenameColumn(
                name: "TargetCustomerId",
                table: "TicketEdges",
                newName: "TargetPartyId");

            migrationBuilder.RenameColumn(
                name: "SourceCustomerId",
                table: "TicketEdges",
                newName: "SourcePartyId");

            migrationBuilder.RenameIndex(
                name: "IX_TicketEdges_TargetCustomerId",
                table: "TicketEdges",
                newName: "IX_TicketEdges_TargetPartyId");

            migrationBuilder.RenameIndex(
                name: "IX_TicketEdges_SourceCustomerId_TargetCustomerId",
                table: "TicketEdges",
                newName: "IX_TicketEdges_SourcePartyId_TargetPartyId");

            migrationBuilder.RenameColumn(
                name: "TargetCustomerId",
                table: "InboundMailboxes",
                newName: "TargetPartyId");

            migrationBuilder.RenameColumn(
                name: "DefaultSourceCustomerId",
                table: "InboundMailboxes",
                newName: "DefaultSourcePartyId");

            migrationBuilder.RenameIndex(
                name: "IX_InboundMailboxes_TargetCustomerId",
                table: "InboundMailboxes",
                newName: "IX_InboundMailboxes_TargetPartyId");

            migrationBuilder.RenameIndex(
                name: "IX_InboundMailboxes_DefaultSourceCustomerId",
                table: "InboundMailboxes",
                newName: "IX_InboundMailboxes_DefaultSourcePartyId");

            migrationBuilder.RenameColumn(
                name: "CustomerId",
                table: "ChannelParticipants",
                newName: "PartyId");

            migrationBuilder.RenameIndex(
                name: "IX_ChannelParticipants_CustomerId",
                table: "ChannelParticipants",
                newName: "IX_ChannelParticipants_PartyId");

            migrationBuilder.AddColumn<long>(
                name: "Id",
                table: "Tickets",
                type: "bigint",
                nullable: false,
                defaultValue: 0L)
                .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn);

            migrationBuilder.AddColumn<string>(
                name: "Reference",
                table: "Tickets",
                type: "character varying(14)",
                maxLength: 14,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<long>(
                name: "TicketId",
                table: "TicketChannels",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "TenantId",
                table: "StoredFiles",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "TicketId",
                table: "ProjectTasks",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "TenantId",
                table: "Notifications",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "TicketId",
                table: "Notifications",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "TenantId",
                table: "InboundMailboxes",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "TenantId",
                table: "InboundEmails",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "TicketId",
                table: "InboundEmails",
                type: "bigint",
                nullable: true);

            migrationBuilder.AlterColumn<bool>(
                name: "ProjectsEnabled",
                table: "Parties",
                type: "boolean",
                nullable: true,
                oldClrType: typeof(bool),
                oldType: "boolean");

            migrationBuilder.AlterColumn<string>(
                name: "Name",
                table: "Parties",
                type: "character varying(128)",
                maxLength: 128,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AddColumn<string>(
                name: "Kind",
                table: "Parties",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<long>(
                name: "TenantId",
                table: "Parties",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddPrimaryKey(
                name: "PK_Tickets",
                table: "Tickets",
                column: "Id");

            migrationBuilder.AddPrimaryKey(
                name: "PK_Parties",
                table: "Parties",
                column: "Id");

            migrationBuilder.CreateTable(
                name: "PartyMembers",
                columns: table => new
                {
                    PartyId = table.Column<long>(type: "bigint", nullable: false),
                    UserId = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PartyMembers", x => new { x.PartyId, x.UserId });
                    table.ForeignKey(
                        name: "FK_PartyMembers_Parties_PartyId",
                        column: x => x.PartyId,
                        principalTable: "Parties",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_PartyMembers_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "TenantTickets",
                columns: table => new
                {
                    TenantId = table.Column<long>(type: "bigint", nullable: false),
                    TicketId = table.Column<long>(type: "bigint", nullable: false),
                    Number = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TenantTickets", x => new { x.TenantId, x.TicketId });
                    table.ForeignKey(
                        name: "FK_TenantTickets_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TenantTickets_Tickets_TicketId",
                        column: x => x.TicketId,
                        principalTable: "Tickets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Tickets_Reference",
                table: "Tickets",
                column: "Reference",
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_TicketEdges_DifferentParties",
                table: "TicketEdges",
                sql: "\"SourcePartyId\" <> \"TargetPartyId\"");

            migrationBuilder.CreateIndex(
                name: "IX_TicketChannels_TicketId",
                table: "TicketChannels",
                column: "TicketId");

            migrationBuilder.CreateIndex(
                name: "IX_StoredFiles_TenantId",
                table: "StoredFiles",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_ProjectTasks_TicketId",
                table: "ProjectTasks",
                column: "TicketId",
                unique: true,
                filter: "\"TicketId\" IS NOT NULL AND \"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_Notifications_TenantId",
                table: "Notifications",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_Notifications_TicketId",
                table: "Notifications",
                column: "TicketId");

            migrationBuilder.CreateIndex(
                name: "IX_Notifications_UserId_TenantId_ReadAt_CreatedAt",
                table: "Notifications",
                columns: new[] { "UserId", "TenantId", "ReadAt", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_InboundMailboxes_TenantId",
                table: "InboundMailboxes",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_InboundEmails_TenantId",
                table: "InboundEmails",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_InboundEmails_TicketId",
                table: "InboundEmails",
                column: "TicketId");

            migrationBuilder.CreateIndex(
                name: "IX_Parties_TenantId_Kind_Name",
                table: "Parties",
                columns: new[] { "TenantId", "Kind", "Name" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_PartyMembers_UserId",
                table: "PartyMembers",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_TenantTickets_TenantId_Number",
                table: "TenantTickets",
                columns: new[] { "TenantId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TenantTickets_TicketId",
                table: "TenantTickets",
                column: "TicketId");

            migrationBuilder.AddForeignKey(
                name: "FK_ChannelParticipants_Parties_PartyId",
                table: "ChannelParticipants",
                column: "PartyId",
                principalTable: "Parties",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_InboundEmails_Tenants_TenantId",
                table: "InboundEmails",
                column: "TenantId",
                principalTable: "Tenants",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_InboundEmails_Tickets_TicketId",
                table: "InboundEmails",
                column: "TicketId",
                principalTable: "Tickets",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_InboundMailboxes_Parties_DefaultSourcePartyId",
                table: "InboundMailboxes",
                column: "DefaultSourcePartyId",
                principalTable: "Parties",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_InboundMailboxes_Parties_TargetPartyId",
                table: "InboundMailboxes",
                column: "TargetPartyId",
                principalTable: "Parties",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_InboundMailboxes_Tenants_TenantId",
                table: "InboundMailboxes",
                column: "TenantId",
                principalTable: "Tenants",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Notifications_Tenants_TenantId",
                table: "Notifications",
                column: "TenantId",
                principalTable: "Tenants",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Notifications_Tickets_TicketId",
                table: "Notifications",
                column: "TicketId",
                principalTable: "Tickets",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_Parties_Tenants_TenantId",
                table: "Parties",
                column: "TenantId",
                principalTable: "Tenants",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Projects_Parties_CustomerId",
                table: "Projects",
                column: "CustomerId",
                principalTable: "Parties",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_ProjectTasks_Tickets_TicketId",
                table: "ProjectTasks",
                column: "TicketId",
                principalTable: "Tickets",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_StoredFiles_Tenants_TenantId",
                table: "StoredFiles",
                column: "TenantId",
                principalTable: "Tenants",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_TicketChannels_Tickets_TicketId",
                table: "TicketChannels",
                column: "TicketId",
                principalTable: "Tickets",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_TicketEdges_Parties_SourcePartyId",
                table: "TicketEdges",
                column: "SourcePartyId",
                principalTable: "Parties",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_TicketEdges_Parties_TargetPartyId",
                table: "TicketEdges",
                column: "TargetPartyId",
                principalTable: "Parties",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            // The global ticket numbers are gone (their column and sequence were dropped above).
            migrationBuilder.Sql("DROP FUNCTION next_ticket_number();");

            // Per-tenant ticket numbers (R27, R39): "T" + 2-digit UTC year + a counter restarting
            // every year for each tenant, 6 digits and more without truncation (T26000001…).
            // Set before insert; EF reads the value back (TenantTicket.Number).
            migrationBuilder.Sql("""
                CREATE FUNCTION set_tenant_ticket_number() RETURNS trigger
                LANGUAGE plpgsql AS $$
                DECLARE
                    y int := extract(year from (now() at time zone 'utc'))::int;
                    n bigint;
                BEGIN
                    n := next_tenant_value(NEW."TenantId", 'TICKET', y);
                    NEW."Number" := 'T' || lpad((y % 100)::text, 2, '0')
                                    || lpad(n::text, greatest(6, length(n::text)), '0');
                    RETURN NEW;
                END;
                $$;

                CREATE TRIGGER "TR_TenantTickets_Number"
                    BEFORE INSERT ON "TenantTickets"
                    FOR EACH ROW EXECUTE FUNCTION set_tenant_ticket_number();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER "TR_TenantTickets_Number" ON "TenantTickets";
                DROP FUNCTION set_tenant_ticket_number();
                """);

            // Back to the global numbers: data is cleared (it cannot be mapped back).
            migrationBuilder.Sql("""
                TRUNCATE "Tickets", "TicketEdges", "Parties", "InboundMailboxes", "Notifications",
                         "Projects", "StoredFiles"
                RESTART IDENTITY CASCADE;
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_ChannelParticipants_Parties_PartyId",
                table: "ChannelParticipants");

            migrationBuilder.DropForeignKey(
                name: "FK_InboundEmails_Tenants_TenantId",
                table: "InboundEmails");

            migrationBuilder.DropForeignKey(
                name: "FK_InboundEmails_Tickets_TicketId",
                table: "InboundEmails");

            migrationBuilder.DropForeignKey(
                name: "FK_InboundMailboxes_Parties_DefaultSourcePartyId",
                table: "InboundMailboxes");

            migrationBuilder.DropForeignKey(
                name: "FK_InboundMailboxes_Parties_TargetPartyId",
                table: "InboundMailboxes");

            migrationBuilder.DropForeignKey(
                name: "FK_InboundMailboxes_Tenants_TenantId",
                table: "InboundMailboxes");

            migrationBuilder.DropForeignKey(
                name: "FK_Notifications_Tenants_TenantId",
                table: "Notifications");

            migrationBuilder.DropForeignKey(
                name: "FK_Notifications_Tickets_TicketId",
                table: "Notifications");

            migrationBuilder.DropForeignKey(
                name: "FK_Parties_Tenants_TenantId",
                table: "Parties");

            migrationBuilder.DropForeignKey(
                name: "FK_Projects_Parties_CustomerId",
                table: "Projects");

            migrationBuilder.DropForeignKey(
                name: "FK_ProjectTasks_Tickets_TicketId",
                table: "ProjectTasks");

            migrationBuilder.DropForeignKey(
                name: "FK_StoredFiles_Tenants_TenantId",
                table: "StoredFiles");

            migrationBuilder.DropForeignKey(
                name: "FK_TicketChannels_Tickets_TicketId",
                table: "TicketChannels");

            migrationBuilder.DropForeignKey(
                name: "FK_TicketEdges_Parties_SourcePartyId",
                table: "TicketEdges");

            migrationBuilder.DropForeignKey(
                name: "FK_TicketEdges_Parties_TargetPartyId",
                table: "TicketEdges");

            migrationBuilder.DropTable(
                name: "PartyMembers");

            migrationBuilder.DropTable(
                name: "TenantTickets");

            migrationBuilder.DropPrimaryKey(
                name: "PK_Tickets",
                table: "Tickets");

            migrationBuilder.DropIndex(
                name: "IX_Tickets_Reference",
                table: "Tickets");

            migrationBuilder.DropCheckConstraint(
                name: "CK_TicketEdges_DifferentParties",
                table: "TicketEdges");

            migrationBuilder.DropIndex(
                name: "IX_TicketChannels_TicketId",
                table: "TicketChannels");

            migrationBuilder.DropIndex(
                name: "IX_StoredFiles_TenantId",
                table: "StoredFiles");

            migrationBuilder.DropIndex(
                name: "IX_ProjectTasks_TicketId",
                table: "ProjectTasks");

            migrationBuilder.DropIndex(
                name: "IX_Notifications_TenantId",
                table: "Notifications");

            migrationBuilder.DropIndex(
                name: "IX_Notifications_TicketId",
                table: "Notifications");

            migrationBuilder.DropIndex(
                name: "IX_Notifications_UserId_TenantId_ReadAt_CreatedAt",
                table: "Notifications");

            migrationBuilder.DropIndex(
                name: "IX_InboundMailboxes_TenantId",
                table: "InboundMailboxes");

            migrationBuilder.DropIndex(
                name: "IX_InboundEmails_TenantId",
                table: "InboundEmails");

            migrationBuilder.DropIndex(
                name: "IX_InboundEmails_TicketId",
                table: "InboundEmails");

            migrationBuilder.DropPrimaryKey(
                name: "PK_Parties",
                table: "Parties");

            migrationBuilder.DropIndex(
                name: "IX_Parties_TenantId_Kind_Name",
                table: "Parties");

            migrationBuilder.DropColumn(
                name: "Id",
                table: "Tickets");

            migrationBuilder.DropColumn(
                name: "Reference",
                table: "Tickets");

            migrationBuilder.DropColumn(
                name: "TicketId",
                table: "TicketChannels");

            migrationBuilder.DropColumn(
                name: "TenantId",
                table: "StoredFiles");

            migrationBuilder.DropColumn(
                name: "TicketId",
                table: "ProjectTasks");

            migrationBuilder.DropColumn(
                name: "TenantId",
                table: "Notifications");

            migrationBuilder.DropColumn(
                name: "TicketId",
                table: "Notifications");

            migrationBuilder.DropColumn(
                name: "TenantId",
                table: "InboundMailboxes");

            migrationBuilder.DropColumn(
                name: "TenantId",
                table: "InboundEmails");

            migrationBuilder.DropColumn(
                name: "TicketId",
                table: "InboundEmails");

            migrationBuilder.DropColumn(
                name: "Kind",
                table: "Parties");

            migrationBuilder.DropColumn(
                name: "TenantId",
                table: "Parties");

            migrationBuilder.RenameTable(
                name: "Parties",
                newName: "Customers");

            migrationBuilder.RenameColumn(
                name: "TargetPartyId",
                table: "TicketEdges",
                newName: "TargetCustomerId");

            migrationBuilder.RenameColumn(
                name: "SourcePartyId",
                table: "TicketEdges",
                newName: "SourceCustomerId");

            migrationBuilder.RenameIndex(
                name: "IX_TicketEdges_TargetPartyId",
                table: "TicketEdges",
                newName: "IX_TicketEdges_TargetCustomerId");

            migrationBuilder.RenameIndex(
                name: "IX_TicketEdges_SourcePartyId_TargetPartyId",
                table: "TicketEdges",
                newName: "IX_TicketEdges_SourceCustomerId_TargetCustomerId");

            migrationBuilder.RenameColumn(
                name: "TargetPartyId",
                table: "InboundMailboxes",
                newName: "TargetCustomerId");

            migrationBuilder.RenameColumn(
                name: "DefaultSourcePartyId",
                table: "InboundMailboxes",
                newName: "DefaultSourceCustomerId");

            migrationBuilder.RenameIndex(
                name: "IX_InboundMailboxes_TargetPartyId",
                table: "InboundMailboxes",
                newName: "IX_InboundMailboxes_TargetCustomerId");

            migrationBuilder.RenameIndex(
                name: "IX_InboundMailboxes_DefaultSourcePartyId",
                table: "InboundMailboxes",
                newName: "IX_InboundMailboxes_DefaultSourceCustomerId");

            migrationBuilder.RenameColumn(
                name: "PartyId",
                table: "ChannelParticipants",
                newName: "CustomerId");

            migrationBuilder.RenameIndex(
                name: "IX_ChannelParticipants_PartyId",
                table: "ChannelParticipants",
                newName: "IX_ChannelParticipants_CustomerId");

            migrationBuilder.CreateSequence(
                name: "TicketNumbers");

            // Same function as the AddTicket migration (needed by the Number column default below).
            migrationBuilder.Sql("""
                CREATE FUNCTION next_ticket_number() RETURNS text
                LANGUAGE sql VOLATILE AS $$
                    SELECT 'TI' || lpad(n::text, greatest(6, length(n::text)), '0')
                    FROM (SELECT nextval('"TicketNumbers"') AS n) AS s
                $$;
                """);

            migrationBuilder.AddColumn<string>(
                name: "Number",
                table: "Tickets",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValueSql: "next_ticket_number()");

            migrationBuilder.AddColumn<string>(
                name: "TicketNumber",
                table: "TicketChannels",
                type: "character varying(16)",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "TicketNumber",
                table: "ProjectTasks",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TicketNumber",
                table: "Notifications",
                type: "character varying(16)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TicketNumber",
                table: "InboundEmails",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AlterColumn<bool>(
                name: "ProjectsEnabled",
                table: "Customers",
                type: "boolean",
                nullable: false,
                defaultValue: false,
                oldClrType: typeof(bool),
                oldType: "boolean",
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "Name",
                table: "Customers",
                type: "text",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(128)",
                oldMaxLength: 128);

            migrationBuilder.AddPrimaryKey(
                name: "PK_Tickets",
                table: "Tickets",
                column: "Number");

            migrationBuilder.AddPrimaryKey(
                name: "PK_Customers",
                table: "Customers",
                column: "Id");

            migrationBuilder.CreateTable(
                name: "CustomerMembers",
                columns: table => new
                {
                    CustomerId = table.Column<long>(type: "bigint", nullable: false),
                    UserId = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CustomerMembers", x => new { x.CustomerId, x.UserId });
                    table.ForeignKey(
                        name: "FK_CustomerMembers_Customers_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "Customers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_CustomerMembers_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_TicketEdges_DifferentCustomers",
                table: "TicketEdges",
                sql: "\"SourceCustomerId\" <> \"TargetCustomerId\"");

            migrationBuilder.CreateIndex(
                name: "IX_TicketChannels_TicketNumber",
                table: "TicketChannels",
                column: "TicketNumber");

            migrationBuilder.CreateIndex(
                name: "IX_ProjectTasks_TicketNumber",
                table: "ProjectTasks",
                column: "TicketNumber",
                unique: true,
                filter: "\"TicketNumber\" IS NOT NULL AND \"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_Notifications_TicketNumber",
                table: "Notifications",
                column: "TicketNumber");

            migrationBuilder.CreateIndex(
                name: "IX_Notifications_UserId_ReadAt_CreatedAt",
                table: "Notifications",
                columns: new[] { "UserId", "ReadAt", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_InboundEmails_TicketNumber",
                table: "InboundEmails",
                column: "TicketNumber");

            migrationBuilder.CreateIndex(
                name: "IX_CustomerMembers_UserId",
                table: "CustomerMembers",
                column: "UserId");

            migrationBuilder.AddForeignKey(
                name: "FK_ChannelParticipants_Customers_CustomerId",
                table: "ChannelParticipants",
                column: "CustomerId",
                principalTable: "Customers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_InboundEmails_Tickets_TicketNumber",
                table: "InboundEmails",
                column: "TicketNumber",
                principalTable: "Tickets",
                principalColumn: "Number",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_InboundMailboxes_Customers_DefaultSourceCustomerId",
                table: "InboundMailboxes",
                column: "DefaultSourceCustomerId",
                principalTable: "Customers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_InboundMailboxes_Customers_TargetCustomerId",
                table: "InboundMailboxes",
                column: "TargetCustomerId",
                principalTable: "Customers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Notifications_Tickets_TicketNumber",
                table: "Notifications",
                column: "TicketNumber",
                principalTable: "Tickets",
                principalColumn: "Number",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_Projects_Customers_CustomerId",
                table: "Projects",
                column: "CustomerId",
                principalTable: "Customers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_ProjectTasks_Tickets_TicketNumber",
                table: "ProjectTasks",
                column: "TicketNumber",
                principalTable: "Tickets",
                principalColumn: "Number",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_TicketChannels_Tickets_TicketNumber",
                table: "TicketChannels",
                column: "TicketNumber",
                principalTable: "Tickets",
                principalColumn: "Number",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_TicketEdges_Customers_SourceCustomerId",
                table: "TicketEdges",
                column: "SourceCustomerId",
                principalTable: "Customers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_TicketEdges_Customers_TargetCustomerId",
                table: "TicketEdges",
                column: "TargetCustomerId",
                principalTable: "Customers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}
