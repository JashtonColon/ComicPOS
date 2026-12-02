using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComicPos.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddDistributorArchive : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Issues_SeriesId",
                table: "Issues");

            migrationBuilder.AddColumn<string>(
                name: "Distributor",
                table: "Covers",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "HiResImagePath",
                table: "Covers",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "HiResWidth",
                table: "Covers",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SourceFileId",
                table: "Covers",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SourceRowKey",
                table: "Covers",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "SourceFiles",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Distributor = table.Column<string>(type: "TEXT", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", nullable: false),
                    Period = table.Column<string>(type: "TEXT", nullable: false),
                    RelativePath = table.Column<string>(type: "TEXT", nullable: false),
                    OriginalName = table.Column<string>(type: "TEXT", nullable: false),
                    Sha256 = table.Column<string>(type: "TEXT", nullable: false),
                    SizeBytes = table.Column<long>(type: "INTEGER", nullable: false),
                    SourceUrl = table.Column<string>(type: "TEXT", nullable: true),
                    DownloadedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ImportedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    RowCount = table.Column<int>(type: "INTEGER", nullable: true),
                    ImportError = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SourceFiles", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Issues_SeriesId_IssueNumber",
                table: "Issues",
                columns: new[] { "SeriesId", "IssueNumber" });

            migrationBuilder.CreateIndex(
                name: "IX_Covers_SourceFileId",
                table: "Covers",
                column: "SourceFileId");

            migrationBuilder.CreateIndex(
                name: "IX_Covers_SourceRowKey",
                table: "Covers",
                column: "SourceRowKey");

            migrationBuilder.CreateIndex(
                name: "IX_SourceFiles_Distributor_Period_Sha256",
                table: "SourceFiles",
                columns: new[] { "Distributor", "Period", "Sha256" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SourceFiles_Sha256",
                table: "SourceFiles",
                column: "Sha256");

            migrationBuilder.AddForeignKey(
                name: "FK_Covers_SourceFiles_SourceFileId",
                table: "Covers",
                column: "SourceFileId",
                principalTable: "SourceFiles",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Covers_SourceFiles_SourceFileId",
                table: "Covers");

            migrationBuilder.DropTable(
                name: "SourceFiles");

            migrationBuilder.DropIndex(
                name: "IX_Issues_SeriesId_IssueNumber",
                table: "Issues");

            migrationBuilder.DropIndex(
                name: "IX_Covers_SourceFileId",
                table: "Covers");

            migrationBuilder.DropIndex(
                name: "IX_Covers_SourceRowKey",
                table: "Covers");

            migrationBuilder.DropColumn(
                name: "Distributor",
                table: "Covers");

            migrationBuilder.DropColumn(
                name: "HiResImagePath",
                table: "Covers");

            migrationBuilder.DropColumn(
                name: "HiResWidth",
                table: "Covers");

            migrationBuilder.DropColumn(
                name: "SourceFileId",
                table: "Covers");

            migrationBuilder.DropColumn(
                name: "SourceRowKey",
                table: "Covers");

            migrationBuilder.CreateIndex(
                name: "IX_Issues_SeriesId",
                table: "Issues",
                column: "SeriesId");
        }
    }
}
