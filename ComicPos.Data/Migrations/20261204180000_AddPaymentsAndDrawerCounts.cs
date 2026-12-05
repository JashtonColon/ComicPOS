using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComicPos.Data.Migrations
{
    // How each sale was paid + cash drawer counts (2026-12-04). Hand-written
    // like AddIssueFormat; the snapshot was updated to match.
    [DbContext(typeof(ComicDbContext))]
    [Migration("20261204180000_AddPaymentsAndDrawerCounts")]
    public partial class AddPaymentsAndDrawerCounts : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(name: "PaymentMethod", table: "Sales", type: "TEXT", nullable: true);
            migrationBuilder.AddColumn<decimal>(name: "CashAmount", table: "Sales", type: "TEXT", nullable: false, defaultValue: 0m);
            migrationBuilder.AddColumn<decimal>(name: "Tax", table: "Sales", type: "TEXT", nullable: true);

            migrationBuilder.CreateTable(
                name: "DrawerCounts",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false).Annotation("Sqlite:Autoincrement", true),
                    CountedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    IsClose = table.Column<bool>(type: "INTEGER", nullable: false),
                    WorkerName = table.Column<string>(type: "TEXT", nullable: true),
                    Hundreds = table.Column<int>(type: "INTEGER", nullable: false),
                    Fifties = table.Column<int>(type: "INTEGER", nullable: false),
                    Twenties = table.Column<int>(type: "INTEGER", nullable: false),
                    Tens = table.Column<int>(type: "INTEGER", nullable: false),
                    Fives = table.Column<int>(type: "INTEGER", nullable: false),
                    Twos = table.Column<int>(type: "INTEGER", nullable: false),
                    Ones = table.Column<int>(type: "INTEGER", nullable: false),
                    Coins = table.Column<decimal>(type: "TEXT", nullable: false)
                },
                constraints: table => table.PrimaryKey("PK_DrawerCounts", x => x.Id));
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "DrawerCounts");
            migrationBuilder.DropColumn(name: "PaymentMethod", table: "Sales");
            migrationBuilder.DropColumn(name: "CashAmount", table: "Sales");
            migrationBuilder.DropColumn(name: "Tax", table: "Sales");
        }
    }
}
