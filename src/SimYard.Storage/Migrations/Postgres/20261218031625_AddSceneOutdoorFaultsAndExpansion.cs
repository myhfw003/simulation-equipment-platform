using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SimYard.Storage.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddSceneOutdoorFaultsAndExpansion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "FaultsJson",
                table: "Scenes",
                type: "TEXT",
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.AddColumn<string>(
                name: "OutdoorJson",
                table: "Scenes",
                type: "TEXT",
                nullable: false,
                defaultValue: "{}");

            migrationBuilder.AddColumn<string>(
                name: "ExpansionJson",
                table: "SceneInstances",
                type: "TEXT",
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.AddColumn<bool>(
                name: "PersistExpansion",
                table: "SceneInstances",
                type: "boolean",
                nullable: false,
                defaultValue: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FaultsJson",
                table: "Scenes");

            migrationBuilder.DropColumn(
                name: "OutdoorJson",
                table: "Scenes");

            migrationBuilder.DropColumn(
                name: "ExpansionJson",
                table: "SceneInstances");

            migrationBuilder.DropColumn(
                name: "PersistExpansion",
                table: "SceneInstances");
        }
    }
}
