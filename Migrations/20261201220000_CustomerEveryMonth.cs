using CleanHub.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CleanHub.Migrations
{
    /// <summary>
    /// Customers.EveryMonth (bit, default 0) – фактура секој месец (Креирај збирна за фирми).
    /// </summary>
    [DbContext(typeof(ApplicationDbContext))]
    [Migration("20261201220000_CustomerEveryMonth")]
    public partial class CustomerEveryMonth : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "EveryMonth",
                table: "Customers",
                type: "bit",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "EveryMonth",
                table: "Customers");
        }
    }
}
