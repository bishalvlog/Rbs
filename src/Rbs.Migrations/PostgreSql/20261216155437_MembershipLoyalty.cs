using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rbs.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class MembershipLoyalty : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<byte>(
                name: "Type",
                table: "LoyaltyTransactions",
                type: "smallint",
                nullable: false,
                defaultValue: (byte)0);

            migrationBuilder.AddColumn<int>(
                name: "PointsCost",
                table: "Discounts",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "IsMember",
                table: "Customers",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "MemberSince",
                table: "Customers",
                type: "timestamp without time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "OfferPointsRedeemed",
                table: "Bills",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            // existing history: reversals by their reason, other negative rows were redemptions, positive rows were earnings
            migrationBuilder.Sql("""
                UPDATE "LoyaltyTransactions" SET "Type" = CASE WHEN "Reason" LIKE 'Reversed%' THEN 3 WHEN "Points" < 0 THEN 2 ELSE 1 END WHERE "Type" = 0;
                """);
            // customers who already collected points keep them as members (member since their first points row)
            migrationBuilder.Sql("""
                UPDATE "Customers" c SET "IsMember" = TRUE,
                    "MemberSince" = COALESCE((SELECT MIN(l."CreatedAt") FROM "LoyaltyTransactions" l WHERE l."CustomerId" = c."CustomerId"), timezone('utc', now()))
                WHERE c."LoyaltyPoints" <> 0 OR EXISTS (SELECT 1 FROM "LoyaltyTransactions" l WHERE l."CustomerId" = c."CustomerId");
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Type",
                table: "LoyaltyTransactions");

            migrationBuilder.DropColumn(
                name: "PointsCost",
                table: "Discounts");

            migrationBuilder.DropColumn(
                name: "IsMember",
                table: "Customers");

            migrationBuilder.DropColumn(
                name: "MemberSince",
                table: "Customers");

            migrationBuilder.DropColumn(
                name: "OfferPointsRedeemed",
                table: "Bills");
        }
    }
}
