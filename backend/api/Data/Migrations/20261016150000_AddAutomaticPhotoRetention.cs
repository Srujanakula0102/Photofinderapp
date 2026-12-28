using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using PhotosFinder.Api.Data;

#nullable disable

namespace PhotosFinder.Api.Data.Migrations;

[DbContext(typeof(PhotosFinderDbContext))]
[Migration("20261016150000_AddAutomaticPhotoRetention")]
public partial class AddAutomaticPhotoRetention : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "AutomaticPhotoDeletionEnabled",
            table: "Events",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.Sql("UPDATE \"Events\" SET \"RetentionDays\" = 60 WHERE \"RetentionDays\" NOT IN (20, 40, 60)");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "AutomaticPhotoDeletionEnabled", table: "Events");
    }
}
