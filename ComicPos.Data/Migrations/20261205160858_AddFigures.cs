using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComicPos.Data.Migrations
{
    // Figures (2026-12-05): JBK merchandise sold by barcode. A sale line now
    // holds a cover OR a figure, so CoverId becomes nullable - SQLite can't
    // change that in place, so EF rebuilds SaleLines (rows are copied as-is).
    // The cover link loses its old ON DELETE CASCADE: deleting a sold cover is
    // now refused instead of silently deleting its sales.
    public partial class AddFigures : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_SaleLines_Covers_CoverId",
                table: "SaleLines");

            migrationBuilder.AlterColumn<int>(
                name: "CoverId",
                table: "SaleLines",
                type: "INTEGER",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "INTEGER");

            migrationBuilder.AddColumn<int>(
                name: "FigureId",
                table: "SaleLines",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Figures",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Brand = table.Column<string>(type: "TEXT", nullable: true),
                    Kind = table.Column<string>(type: "TEXT", nullable: true),
                    Barcode = table.Column<string>(type: "TEXT", nullable: false),
                    Price = table.Column<decimal>(type: "TEXT", nullable: false),
                    StockQuantity = table.Column<int>(type: "INTEGER", nullable: false),
                    ImagePath = table.Column<string>(type: "TEXT", nullable: true),
                    Source = table.Column<string>(type: "TEXT", nullable: true),
                    SourceHandle = table.Column<string>(type: "TEXT", nullable: true),
                    SourceUpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    AvailableAtSource = table.Column<bool>(type: "INTEGER", nullable: false),
                    AddedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Figures", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SaleLines_FigureId",
                table: "SaleLines",
                column: "FigureId");

            migrationBuilder.CreateIndex(
                name: "IX_Figures_Barcode",
                table: "Figures",
                column: "Barcode",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_SaleLines_Covers_CoverId",
                table: "SaleLines",
                column: "CoverId",
                principalTable: "Covers",
                principalColumn: "Id");

            migrationBuilder.AddForeignKey(
                name: "FK_SaleLines_Figures_FigureId",
                table: "SaleLines",
                column: "FigureId",
                principalTable: "Figures",
                principalColumn: "Id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_SaleLines_Covers_CoverId",
                table: "SaleLines");

            migrationBuilder.DropForeignKey(
                name: "FK_SaleLines_Figures_FigureId",
                table: "SaleLines");

            migrationBuilder.DropTable(
                name: "Figures");

            migrationBuilder.DropIndex(
                name: "IX_SaleLines_FigureId",
                table: "SaleLines");

            migrationBuilder.DropColumn(
                name: "FigureId",
                table: "SaleLines");

            migrationBuilder.AlterColumn<int>(
                name: "CoverId",
                table: "SaleLines",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "INTEGER",
                oldNullable: true);

            migrationBuilder.AddForeignKey(
                name: "FK_SaleLines_Covers_CoverId",
                table: "SaleLines",
                column: "CoverId",
                principalTable: "Covers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
