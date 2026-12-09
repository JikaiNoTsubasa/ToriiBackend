using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Torii.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddedFolders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "FolderId",
                table: "ProjectTasks",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "TaskFolders",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ProjectId = table.Column<long>(type: "bigint", nullable: false),
                    ParentId = table.Column<long>(type: "bigint", nullable: true),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedById = table.Column<long>(type: "bigint", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedById = table.Column<long>(type: "bigint", nullable: true),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedById = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TaskFolders", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TaskFolders_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TaskFolders_TaskFolders_ParentId",
                        column: x => x.ParentId,
                        principalTable: "TaskFolders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ProjectTasks_FolderId",
                table: "ProjectTasks",
                column: "FolderId");

            migrationBuilder.CreateIndex(
                name: "IX_TaskFolders_ParentId",
                table: "TaskFolders",
                column: "ParentId");

            migrationBuilder.CreateIndex(
                name: "IX_TaskFolders_ProjectId_ParentId_Position",
                table: "TaskFolders",
                columns: new[] { "ProjectId", "ParentId", "Position" });

            migrationBuilder.AddForeignKey(
                name: "FK_ProjectTasks_TaskFolders_FolderId",
                table: "ProjectTasks",
                column: "FolderId",
                principalTable: "TaskFolders",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ProjectTasks_TaskFolders_FolderId",
                table: "ProjectTasks");

            migrationBuilder.DropTable(
                name: "TaskFolders");

            migrationBuilder.DropIndex(
                name: "IX_ProjectTasks_FolderId",
                table: "ProjectTasks");

            migrationBuilder.DropColumn(
                name: "FolderId",
                table: "ProjectTasks");
        }
    }
}
