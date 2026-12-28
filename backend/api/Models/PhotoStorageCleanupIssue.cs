namespace PhotosFinder.Api.Models;

public sealed class PhotoStorageCleanupIssue
{
    public Guid Id { get; set; }
    public Guid EventId { get; set; }
    public Guid PhotoId { get; set; }
    public required string FileName { get; set; }
    public required string StorageKey { get; set; }
    public required string Error { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
