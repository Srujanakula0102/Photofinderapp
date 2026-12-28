using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using PhotosFinder.Api.Data;

#nullable disable

namespace PhotosFinder.Api.Data.Migrations;

[DbContext(typeof(PhotosFinderDbContext))]
[Migration("20261022140000_AddEventWatermarkOptions")]
public sealed class AddEventWatermarkOptions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(name: "WatermarkPosition", table: "Events", type: "text", nullable: false, defaultValue: "bottom-right");
        migrationBuilder.AddColumn<string>(name: "WatermarkSize", table: "Events", type: "text", nullable: false, defaultValue: "medium");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "WatermarkPosition", table: "Events");
        migrationBuilder.DropColumn(name: "WatermarkSize", table: "Events");
    }
}
