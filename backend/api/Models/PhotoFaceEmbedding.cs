namespace PhotosFinder.Api.Models;

public sealed class PhotoFaceEmbedding
{
    public Guid Id { get; set; }
    public Guid PhotoId { get; set; }
    public int FaceIndex { get; set; }
    public required float[] Vector { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Photo Photo { get; set; } = null!;
}
