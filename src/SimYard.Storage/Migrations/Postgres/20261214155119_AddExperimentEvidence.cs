using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SimYard.Storage.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddExperimentEvidence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ExperimentKind",
                table: "LessonPublications",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ExperimentAttempts",
                columns: table => new
                {
                    RunId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    LessonId = table.Column<int>(type: "integer", nullable: false),
                    StudentAccountId = table.Column<int>(type: "integer", nullable: false),
                    StudentUserName = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    StartedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    EndedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Interrupted = table.Column<bool>(type: "boolean", nullable: false),
                    LastSequence = table.Column<int>(type: "integer", nullable: false)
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
                    IsServerEvent = table.Column<bool>(type: "boolean", nullable: false),
                    Kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    TagId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    ElapsedSeconds = table.Column<double>(type: "double precision", nullable: false)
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
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ExperimentSignals");

            migrationBuilder.DropTable(
                name: "ExperimentAttempts");

            migrationBuilder.DropColumn(
                name: "ExperimentKind",
                table: "LessonPublications");
        }
    }
}
