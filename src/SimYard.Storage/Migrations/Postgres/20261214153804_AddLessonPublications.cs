using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace SimYard.Storage.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddLessonPublications : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "LessonPublications",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    OwnerAccountId = table.Column<int>(type: "integer", nullable: false),
                    Title = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Instructions = table.Column<string>(type: "character varying(4096)", maxLength: 4096, nullable: false),
                    SnapshotJson = table.Column<string>(type: "TEXT", nullable: false),
                    SnapshotHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    PublishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LessonPublications", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LessonPublications_Users_OwnerAccountId",
                        column: x => x.OwnerAccountId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "LessonRecipients",
                columns: table => new
                {
                    PublicationId = table.Column<int>(type: "integer", nullable: false),
                    StudentAccountId = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LessonRecipients", x => new { x.PublicationId, x.StudentAccountId });
                    table.ForeignKey(
                        name: "FK_LessonRecipients_LessonPublications_PublicationId",
                        column: x => x.PublicationId,
                        principalTable: "LessonPublications",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_LessonRecipients_Users_StudentAccountId",
                        column: x => x.StudentAccountId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_LessonPublications_OwnerAccountId",
                table: "LessonPublications",
                column: "OwnerAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_LessonRecipients_StudentAccountId_PublicationId",
                table: "LessonRecipients",
                columns: new[] { "StudentAccountId", "PublicationId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "LessonRecipients");

            migrationBuilder.DropTable(
                name: "LessonPublications");
        }
    }
}
