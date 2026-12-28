namespace PhotosFinder.Api.Models;

public sealed class Event
{
    public Guid Id { get; set; }
    public required string Name { get; set; }
    public string? Type { get; set; }
    public DateOnly Date { get; set; }
    public string? Location { get; set; }
    public required string PublicToken { get; set; }
    /// <summary>Calendar days to keep photos after the event date.</summary>
    public int RetentionDays { get; set; } = 2;
    public bool AutomaticPhotoDeletionEnabled { get; set; }
    public bool FaceSearchEnabled { get; set; } = true;
    public bool WatermarkEnabled { get; set; }
    public string? BrandName { get; set; }
    public string? LogoUrl { get; set; }
    public string WatermarkSize { get; set; } = "medium";
    public string WatermarkPosition { get; set; } = "bottom-right";
    public int WatermarkOpacity { get; set; } = 80;
    public DateTimeOffset? ExpiresAt { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
    public List<Position> Positions { get; set; } = [];
    public List<Photo> Photos { get; set; } = [];
}
