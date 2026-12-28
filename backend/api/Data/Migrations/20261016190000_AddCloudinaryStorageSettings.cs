using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using PhotosFinder.Api.Data;

#nullable disable

namespace PhotosFinder.Api.Data.Migrations;

[DbContext(typeof(PhotosFinderDbContext))]
[Migration("20261016190000_AddCloudinaryStorageSettings")]
public partial class AddCloudinaryStorageSettings : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.CreateTable(
        name: "CloudinaryStorageSettings",
        columns: table => new
        {
            Id = table.Column<int>(type: "integer", nullable: false),
            CloudName = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
            ApiKey = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
            EncryptedApiSecret = table.Column<string>(type: "character varying(4096)", maxLength: 4096, nullable: false),
            UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
        },
        constraints: table => table.PrimaryKey("PK_CloudinaryStorageSettings", row => row.Id));

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable(name: "CloudinaryStorageSettings");
}
