using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace SimYard.Storage.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class DropLessonAndExperimentTables : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ExperimentSignals");

            migrationBuilder.DropTable(
                name: "ExperimentAttempts");

            migrationBuilder.DropTable(
                name: "LessonRecipients");

            migrationBuilder.DropTable(
                name: "LessonPublications");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "LessonPublications",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    OwnerAccountId = table.Column<int>(type: "integer", nullable: false),
                    ExperimentKind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    Instructions = table.Column<string>(type: "character varying(4096)", maxLength: 4096, nullable: false),
                    PublishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    SnapshotHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SnapshotJson = table.Column<string>(type: "TEXT", nullable: false),
                    Title = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false)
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

            migrationBuilder.CreateTable(
                name: "ExperimentAttempts",
                columns: table => new
                {
                    RunId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    LessonId = table.Column<int>(type: "integer", nullable: false),
                    StudentAccountId = table.Column<int>(type: "integer", nullable: false),
                    EndedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Interrupted = table.Column<bool>(type: "boolean", nullable: false),
                    LastSequence = table.Column<int>(type: "integer", nullable: false),
                    StartedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    StudentUserName = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExperimentAttempts", x => x.RunId);
                    table.ForeignKey(
                        name: "FK_ExperimentAttempts_LessonRecipients_LessonId_StudentAccount~",
                        columns: x => new { x.LessonId, x.StudentAccountId },
                        principalTable: "LessonRecipients",
                        principalColumns: new[] { "PublicationId", "StudentAccountId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ExperimentSignals",
                columns: table => new
                {
                    RunId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Sequence = table.Column<int>(type: "integer", nullable: false),
                    ElapsedSeconds = table.Column<double>(type: "double precision", nullable: false),
                    IsServerEvent = table.Column<bool>(type: "boolean", nullable: false),
                    Kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    TagId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExperimentSignals", x => new { x.RunId, x.Sequence });
                    table.ForeignKey(
                        name: "FK_ExperimentSignals_ExperimentAttempts_RunId",
                        column: x => x.RunId,
                        principalTable: "ExperimentAttempts",
                        principalColumn: "RunId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ExperimentAttempts_LessonId_StudentAccountId",
                table: "ExperimentAttempts",
                columns: new[] { "LessonId", "StudentAccountId" });

            migrationBuilder.CreateIndex(
                name: "IX_LessonPublications_OwnerAccountId",
                table: "LessonPublications",
                column: "OwnerAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_LessonRecipients_StudentAccountId_PublicationId",
                table: "LessonRecipients",
                columns: new[] { "StudentAccountId", "PublicationId" });
        }
    }
}
