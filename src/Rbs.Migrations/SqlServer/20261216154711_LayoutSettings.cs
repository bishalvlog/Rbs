using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rbs.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class LayoutSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "LayoutJson",
                table: "OutletSettings",
                type: "nvarchar(max)",
                maxLength: -1,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LayoutJson",
                table: "OutletSettings");
        }
    }
}
