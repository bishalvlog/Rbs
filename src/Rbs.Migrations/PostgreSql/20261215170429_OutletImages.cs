using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rbs.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class OutletImages : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "OutletImages",
                columns: table => new
                {
                    OutletId = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<byte>(type: "smallint", nullable: false),
                    ContentType = table.Column<string>(type: "citext", unicode: false, maxLength: 50, nullable: false),
                    Content = table.Column<byte[]>(type: "bytea", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    UpdatedBy = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OutletImages", x => new { x.OutletId, x.Kind });
                    table.ForeignKey(
                        name: "FK_OutletImages_Outlets_OutletId",
                        column: x => x.OutletId,
                        principalTable: "Outlets",
                        principalColumn: "OutletId",
                        onDelete: ReferentialAction.Restrict);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OutletImages");
        }
    }
}
