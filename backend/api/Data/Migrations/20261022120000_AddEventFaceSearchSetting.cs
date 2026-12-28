using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using PhotosFinder.Api.Data;

#nullable disable

namespace PhotosFinder.Api.Data.Migrations;

[DbContext(typeof(PhotosFinderDbContext))]
[Migration("20261022120000_AddEventFaceSearchSetting")]
public sealed class AddEventFaceSearchSetting : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "FaceSearchEnabled",
            table: "Events",
            type: "boolean",
            nullable: false,
            defaultValue: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name: "FaceSearchEnabled", table: "Events");
}
