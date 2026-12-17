using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SimYard.Storage.Migrations
{
    /// <inheritdoc />
    public partial class AddSceneInstanceParticipants : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "InviteCodeHash",
                table: "SceneInstances",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ParticipantsJson",
                table: "SceneInstances",
                type: "TEXT",
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "InviteCodeHash",
                table: "SceneInstances");

            migrationBuilder.DropColumn(
                name: "ParticipantsJson",
                table: "SceneInstances");
        }
    }
}
