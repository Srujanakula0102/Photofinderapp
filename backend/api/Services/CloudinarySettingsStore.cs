using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using PhotosFinder.Api.Data;
using PhotosFinder.Api.Models;

namespace PhotosFinder.Api.Services;

public sealed class CloudinarySettingsStore(IServiceScopeFactory scopeFactory, IDataProtectionProvider protectionProvider)
{
    private readonly IDataProtector _protector = protectionProvider.CreateProtector("PhotosFinder.Cloudinary.ApiSecret.v1");

    public async Task<CloudinaryCredentials?> GetAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PhotosFinderDbContext>();
        var stored = await db.CloudinaryStorageSettings.AsNoTracking().SingleOrDefaultAsync(value => value.Id == 1, cancellationToken);
        if (stored is null) return null;
        try { return new CloudinaryCredentials(stored.CloudName, stored.ApiKey, _protector.Unprotect(stored.EncryptedApiSecret)); }
        catch (Exception exception) when (exception is System.Security.Cryptography.CryptographicException or FormatException)
        {
            throw new InvalidOperationException("Cloudinary credentials could not be decrypted. The server's Data Protection key ring may have changed; re-enter the Cloudinary secret in Admin settings.", exception);
        }
    }

    public async Task SaveAsync(string cloudName, string apiKey, string apiSecret, CancellationToken cancellationToken = default)
    {
        cloudName = cloudName.Trim();
        apiKey = apiKey.Trim();
        apiSecret = apiSecret.Trim();
        if (cloudName.Length is < 1 or > 128 || cloudName.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not '-' and not '_'))
            throw new ArgumentException("Enter a valid Cloudinary cloud name.");
        if (apiKey.Length is < 1 or > 256) throw new ArgumentException("Enter a valid Cloudinary API key.");
        if (apiSecret.Length is < 1 or > 512) throw new ArgumentException("Enter a valid Cloudinary API secret.");

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PhotosFinderDbContext>();
        var stored = await db.CloudinaryStorageSettings.SingleOrDefaultAsync(value => value.Id == 1, cancellationToken);
        if (stored is not null && !string.Equals(stored.CloudName, cloudName, StringComparison.OrdinalIgnoreCase) &&
            await db.Photos.AsNoTracking().AnyAsync(photo => photo.StorageKey.StartsWith("cloudinary:"), cancellationToken))
            throw new ArgumentException("This Cloudinary account already stores photos. Migrate those photos before changing the cloud name.");
        if (stored is null)
        {
            stored = new CloudinaryStorageSettings { Id = 1, CloudName = cloudName, ApiKey = apiKey, EncryptedApiSecret = _protector.Protect(apiSecret), UpdatedAt = DateTimeOffset.UtcNow };
            db.CloudinaryStorageSettings.Add(stored);
        }
        else
        {
            stored.CloudName = cloudName;
            stored.ApiKey = apiKey;
            stored.EncryptedApiSecret = _protector.Protect(apiSecret);
            stored.UpdatedAt = DateTimeOffset.UtcNow;
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<object> GetSafeStatusAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PhotosFinderDbContext>();
        var stored = await db.CloudinaryStorageSettings.AsNoTracking().SingleOrDefaultAsync(value => value.Id == 1, cancellationToken);
        return new
        {
            configured = stored is not null,
            cloudName = stored?.CloudName,
            apiKeyHint = stored is null ? null : $"••••{stored.ApiKey[^Math.Min(stored.ApiKey.Length, 4)..]}",
            updatedAt = stored?.UpdatedAt
        };
    }
}
