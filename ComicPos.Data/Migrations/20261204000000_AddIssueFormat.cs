using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComicPos.Data.Migrations
{
    // Issue.Format: PRH's paperback/hardcover word (2026-12-04). Hand-written:
    // one nullable column, the snapshot was updated to match.
    [DbContext(typeof(ComicDbContext))]
    [Migration("20261204000000_AddIssueFormat")]
    public partial class AddIssueFormat : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) =>
            migrationBuilder.AddColumn<string>(name: "Format", table: "Issues", type: "TEXT", nullable: true);

        protected override void Down(MigrationBuilder migrationBuilder) =>
            migrationBuilder.DropColumn(name: "Format", table: "Issues");
    }
}
