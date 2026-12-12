using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComicPos.Data.Migrations
{
    /// <inheritdoc />
    public partial class CustomHolds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_IssueHolds_Issues_IssueId",
                table: "IssueHolds");

            migrationBuilder.AlterColumn<int>(
                name: "IssueId",
                table: "IssueHolds",
                type: "INTEGER",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "INTEGER");

            migrationBuilder.AddColumn<string>(
                name: "Item",
                table: "IssueHolds",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddForeignKey(
                name: "FK_IssueHolds_Issues_IssueId",
                table: "IssueHolds",
                column: "IssueId",
                principalTable: "Issues",
                principalColumn: "Id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_IssueHolds_Issues_IssueId",
                table: "IssueHolds");

            migrationBuilder.DropColumn(
                name: "Item",
                table: "IssueHolds");

            migrationBuilder.AlterColumn<int>(
                name: "IssueId",
                table: "IssueHolds",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "INTEGER",
                oldNullable: true);

            migrationBuilder.AddForeignKey(
                name: "FK_IssueHolds_Issues_IssueId",
                table: "IssueHolds",
                column: "IssueId",
                principalTable: "Issues",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
