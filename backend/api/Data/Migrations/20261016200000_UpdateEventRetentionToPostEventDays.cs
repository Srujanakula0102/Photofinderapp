using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using PhotosFinder.Api.Data;

#nullable disable

namespace PhotosFinder.Api.Data.Migrations;

[DbContext(typeof(PhotosFinderDbContext))]
[Migration("20261016200000_UpdateEventRetentionToPostEventDays")]
public sealed class UpdateEventRetentionToPostEventDays : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Keep existing events' auto-delete toggle as-is, but make two days after the event the new baseline.
        migrationBuilder.Sql("UPDATE \"Events\" SET \"RetentionDays\" = 2");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // The former values (20, 40, or 60) cannot be reconstructed after normalization.
    }
}
