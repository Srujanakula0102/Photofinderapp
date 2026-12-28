namespace PhotosFinder.Api.Models;

public enum PhotoStatus { Pending, Uploaded, Processing, Indexed, Failed, FaceIndexFailed, DeletionPending }

public sealed class Photo
{
    public Guid Id { get; set; }
    public Guid EventId { get; set; }
    public Guid PositionId { get; set; }
    public Guid? PhotographerId { get; set; }
    public required string FileName { get; set; }
    public required string Sha256 { get; set; }
    public required string StorageKey { get; set; }
    public required string ContentType { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public PhotoStatus Status { get; set; } = PhotoStatus.Pending;
    public DateTimeOffset UploadedAt { get; set; }
    public DateTimeOffset? IndexedAt { get; set; }
    public Event Event { get; set; } = null!;
    public Position Position { get; set; } = null!;
}
