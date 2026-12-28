namespace PhotosFinder.Api.Models;

public sealed class Position
{
    public Guid Id { get; set; }
    public Guid EventId { get; set; }
    public required string Name { get; set; }
    public required string StoragePrefix { get; set; }
    public Event Event { get; set; } = null!;
    public List<Photo> Photos { get; set; } = [];
}
