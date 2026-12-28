namespace PhotosFinder.Api.Models;

public sealed class CloudinaryStorageSettings
{
    public int Id { get; set; } = 1;
    public required string CloudName { get; set; }
    public required string ApiKey { get; set; }
    public required string EncryptedApiSecret { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed record CloudinaryCredentials(string CloudName, string ApiKey, string ApiSecret);
public sealed record UpdateCloudinarySettingsRequest(string CloudName, string ApiKey, string ApiSecret);
