using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComicPos.Data.Migrations
{
    // Customer.DiscountPercent (2026-12-04). Hand-written like AddIssueFormat:
    // one column, the snapshot was updated to match. 0 = no discount.
    [DbContext(typeof(ComicDbContext))]
    [Migration("20261205000000_AddCustomerDiscount")]
    public partial class AddCustomerDiscount : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) =>
            migrationBuilder.AddColumn<decimal>(name: "DiscountPercent", table: "Customers", type: "TEXT", nullable: false, defaultValue: 0m);

        protected override void Down(MigrationBuilder migrationBuilder) =>
            migrationBuilder.DropColumn(name: "DiscountPercent", table: "Customers");
    }
}
