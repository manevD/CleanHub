using CleanHub.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CleanHub.Migrations
{
    /// <summary>
    /// Buildings.BuildingGroup (int, null) – група 1–4 за збирна фактура.
    /// </summary>
    [DbContext(typeof(ApplicationDbContext))]
    [Migration("20261129130000_BuildingGroup")]
    public partial class BuildingGroup : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "BuildingGroup",
                table: "Buildings",
                type: "int",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BuildingGroup",
                table: "Buildings");
        }
    }
}
