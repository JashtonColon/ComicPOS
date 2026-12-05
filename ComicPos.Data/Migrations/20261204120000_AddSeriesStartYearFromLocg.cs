using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ComicPos.Data.Migrations
{
    // Series.StartYearFromLocg (2026-12-04). Hand-written like AddIssueFormat:
    // one column, the snapshot was updated to match.
    [DbContext(typeof(ComicDbContext))]
    [Migration("20261204120000_AddSeriesStartYearFromLocg")]
    public partial class AddSeriesStartYearFromLocg : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) =>
            migrationBuilder.AddColumn<bool>(name: "StartYearFromLocg", table: "AllSeries", type: "INTEGER", nullable: false, defaultValue: false);

        protected override void Down(MigrationBuilder migrationBuilder) =>
            migrationBuilder.DropColumn(name: "StartYearFromLocg", table: "AllSeries");
    }
}
