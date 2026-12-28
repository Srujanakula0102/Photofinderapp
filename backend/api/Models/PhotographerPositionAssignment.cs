namespace PhotosFinder.Api.Models;

public sealed class PhotographerPositionAssignment
{
    public Guid Id { get; set; }
    public Guid PhotographerUserId { get; set; }
    public Guid PositionId { get; set; }
    public Position Position { get; set; } = null!;
    public Guid AssignedByUserId { get; set; }
    public DateTimeOffset AssignedAt { get; set; } = DateTimeOffset.UtcNow;
}
