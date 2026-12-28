using PhotosFinder.Api.Data;
using PhotosFinder.Api.Models;
using PhotosFinder.Api.Storage;

namespace PhotosFinder.Api.Services;

public sealed class PhotoStorageCleanupReporter(
    IPhotoStorage storage,
    IServiceScopeFactory scopeFactory,
    ILogger<PhotoStorageCleanupReporter> logger)
{
    public async Task CleanPartialUploadAsync(Guid eventId, Guid photoId, string fileName, IEnumerable<string> storageKeys)
    {
        foreach (var key in storageKeys.Distinct(StringComparer.Ordinal))
        {
            try { await storage.DeleteAsync(key, CancellationToken.None); }
            catch (Exception exception)
            {
                logger.LogError(exception, "Could not clean up partial upload object {StorageKey} for photo {PhotoId}.", key, photoId);
                try
                {
                    await using var scope = scopeFactory.CreateAsyncScope();
                    var db = scope.ServiceProvider.GetRequiredService<PhotosFinderDbContext>();
                    db.PhotoStorageCleanupIssues.Add(new PhotoStorageCleanupIssue
                    {
                        Id = Guid.NewGuid(), EventId = eventId, PhotoId = photoId,
                        FileName = Path.GetFileName(fileName), StorageKey = key,
                        Error = exception.Message.Length > 2000 ? exception.Message[..2000] : exception.Message,
                        CreatedAt = DateTimeOffset.UtcNow
                    });
                    await db.SaveChangesAsync(CancellationToken.None);
                }
                catch (Exception reportException)
                {
                    logger.LogCritical(reportException, "Could not save the Admin cleanup issue for stored object {StorageKey}.", key);
                }
            }
        }
    }
}
