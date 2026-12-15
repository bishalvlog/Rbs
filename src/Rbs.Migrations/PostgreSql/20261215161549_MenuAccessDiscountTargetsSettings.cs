using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Rbs.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class MenuAccessDiscountTargetsSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<byte>(
                name: "AppliesTo",
                table: "Discounts",
                type: "smallint",
                nullable: false,
                defaultValue: (byte)1); // existing schemes stay whole-bill discounts (DiscountAppliesTo.Bill)

            migrationBuilder.CreateTable(
                name: "DiscountCategories",
                columns: table => new
                {
                    DiscountId = table.Column<int>(type: "integer", nullable: false),
                    CategoryId = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DiscountCategories", x => new { x.DiscountId, x.CategoryId });
                    table.ForeignKey(
                        name: "FK_DiscountCategories_Discounts_DiscountId",
                        column: x => x.DiscountId,
                        principalTable: "Discounts",
                        principalColumn: "DiscountId",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_DiscountCategories_MenuCategories_CategoryId",
                        column: x => x.CategoryId,
                        principalTable: "MenuCategories",
                        principalColumn: "CategoryId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DiscountMenuItems",
                columns: table => new
                {
                    DiscountId = table.Column<int>(type: "integer", nullable: false),
                    MenuItemId = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DiscountMenuItems", x => new { x.DiscountId, x.MenuItemId });
                    table.ForeignKey(
                        name: "FK_DiscountMenuItems_Discounts_DiscountId",
                        column: x => x.DiscountId,
                        principalTable: "Discounts",
                        principalColumn: "DiscountId",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_DiscountMenuItems_MenuItems_MenuItemId",
                        column: x => x.MenuItemId,
                        principalTable: "MenuItems",
                        principalColumn: "MenuItemId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "NavMenus",
                columns: table => new
                {
                    NavMenuId = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ParentId = table.Column<int>(type: "integer", nullable: true),
                    Key = table.Column<string>(type: "citext", unicode: false, maxLength: 50, nullable: false),
                    Title = table.Column<string>(type: "citext", maxLength: 100, nullable: false),
                    Route = table.Column<string>(type: "citext", unicode: false, maxLength: 200, nullable: true),
                    Icon = table.Column<string>(type: "citext", unicode: false, maxLength: 50, nullable: true),
                    SortOrder = table.Column<int>(type: "integer", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    ViewPermissions = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    AddPermissions = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    EditPermissions = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    DeletePermissions = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    CreatedBy = table.Column<int>(type: "integer", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    UpdatedBy = table.Column<int>(type: "integer", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NavMenus", x => x.NavMenuId);
                    table.ForeignKey(
                        name: "FK_NavMenus_NavMenus_ParentId",
                        column: x => x.ParentId,
                        principalTable: "NavMenus",
                        principalColumn: "NavMenuId");
                });

            migrationBuilder.CreateTable(
                name: "SystemSettings",
                columns: table => new
                {
                    SystemSettingId = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Key = table.Column<string>(type: "citext", unicode: false, maxLength: 100, nullable: false),
                    OutletId = table.Column<int>(type: "integer", nullable: true),
                    Value = table.Column<string>(type: "citext", maxLength: 500, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    CreatedBy = table.Column<int>(type: "integer", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    UpdatedBy = table.Column<int>(type: "integer", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SystemSettings", x => x.SystemSettingId);
                    table.ForeignKey(
                        name: "FK_SystemSettings_Outlets_OutletId",
                        column: x => x.OutletId,
                        principalTable: "Outlets",
                        principalColumn: "OutletId");
                });

            migrationBuilder.CreateIndex(
                name: "IX_DiscountCategories_CategoryId",
                table: "DiscountCategories",
                column: "CategoryId");

            migrationBuilder.CreateIndex(
                name: "IX_DiscountMenuItems_MenuItemId",
                table: "DiscountMenuItems",
                column: "MenuItemId");

            migrationBuilder.CreateIndex(
                name: "IX_NavMenus_Key",
                table: "NavMenus",
                column: "Key",
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_NavMenus_ParentId",
                table: "NavMenus",
                column: "ParentId");

            migrationBuilder.CreateIndex(
                name: "IX_SystemSettings_OutletId",
                table: "SystemSettings",
                column: "OutletId");

            migrationBuilder.CreateIndex(
                name: "UX_SystemSettings_Global",
                table: "SystemSettings",
                column: "Key",
                unique: true,
                filter: "\"OutletId\" IS NULL AND \"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "UX_SystemSettings_Outlet",
                table: "SystemSettings",
                columns: new[] { "Key", "OutletId" },
                unique: true,
                filter: "\"OutletId\" IS NOT NULL AND \"IsDeleted\" = false");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DiscountCategories");

            migrationBuilder.DropTable(
                name: "DiscountMenuItems");

            migrationBuilder.DropTable(
                name: "NavMenus");

            migrationBuilder.DropTable(
                name: "SystemSettings");

            migrationBuilder.DropColumn(
                name: "AppliesTo",
                table: "Discounts");
        }
    }
}
