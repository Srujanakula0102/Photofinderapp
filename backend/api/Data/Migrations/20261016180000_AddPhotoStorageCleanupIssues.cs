using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using PhotosFinder.Api.Data;

#nullable disable

namespace PhotosFinder.Api.Data.Migrations;

[DbContext(typeof(PhotosFinderDbContext))]
[Migration("20261016180000_AddPhotoStorageCleanupIssues")]
public partial class AddPhotoStorageCleanupIssues : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "PhotoStorageCleanupIssues",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                EventId = table.Column<Guid>(type: "uuid", nullable: false),
                PhotoId = table.Column<Guid>(type: "uuid", nullable: false),
                FileName = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                StorageKey = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                Error = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_PhotoStorageCleanupIssues", x => x.Id));

        migrationBuilder.CreateIndex(
            name: "IX_PhotoStorageCleanupIssues_EventId_CreatedAt",
            table: "PhotoStorageCleanupIssues",
            columns: new[] { "EventId", "CreatedAt" });
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable(name: "PhotoStorageCleanupIssues");
}
