using Microsoft.EntityFrameworkCore;
using PhotosFinder.Api.Data;
using PhotosFinder.Api.Models;
using PhotosFinder.Api.Storage;

namespace PhotosFinder.Api.Services;

public sealed class PhotoRetentionCleanupService(
    IServiceScopeFactory scopeFactory,
    ILogger<PhotoRetentionCleanupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await DeleteExpiredPhotosAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Automatic photo retention cleanup failed. It will retry in one hour.");
            }

            try
            {
                await Task.Delay(TimeSpan.FromHours(1), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private async Task DeleteExpiredPhotosAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<IPhotoStorage>();
        var lookupDb = scope.ServiceProvider.GetRequiredService<PhotosFinderDbContext>();
        var automaticEvents = await lookupDb.Events.AsNoTracking()
            .Where(eventItem => eventItem.AutomaticPhotoDeletionEnabled)
            .Select(eventItem => new { eventItem.Id, eventItem.Date, eventItem.RetentionDays })
            .ToListAsync(cancellationToken);

        var candidates = await lookupDb.Photos.AsNoTracking()
            .Where(photo => photo.Status == PhotoStatus.DeletionPending)
            .Select(photo => new { photo.EventId, photo.Id }).ToListAsync(cancellationToken);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        foreach (var eventItem in automaticEvents)
        {
            var deletionDate = eventItem.Date.AddDays(eventItem.RetentionDays + 1);
            if (today < deletionDate) continue;
            var expiredPhotos = await lookupDb.Photos.AsNoTracking()
                .Where(photo => photo.EventId == eventItem.Id)
                .Select(photo => new { photo.EventId, photo.Id }).ToListAsync(cancellationToken);
            candidates.AddRange(expiredPhotos);
        }

        foreach (var candidate in candidates.DistinctBy(photo => (photo.EventId, photo.Id)))
        {
            try
            {
                await using var photoScope = scopeFactory.CreateAsyncScope();
                var db = photoScope.ServiceProvider.GetRequiredService<PhotosFinderDbContext>();
                var photo = await db.Photos.SingleOrDefaultAsync(value => value.Id == candidate.Id && value.EventId == candidate.EventId, cancellationToken);
                if (photo is null) continue;
                photo.Status = PhotoStatus.DeletionPending;
                var embeddings = await db.PhotoFaceEmbeddings.Where(face => face.PhotoId == photo.Id).ToListAsync(cancellationToken);
                db.PhotoFaceEmbeddings.RemoveRange(embeddings);
                await db.SaveChangesAsync(cancellationToken);

                // The committed tombstone keeps a partially cleaned file set out of guest galleries and face search.
                if (!CloudinaryPhotoStorage.IsCloudinaryKey(photo.StorageKey))
                {
                    await storage.DeleteAsync(storage.GetVariantKey(photo.StorageKey, candidate.EventId, photo.Id, "preview"), cancellationToken);
                    await storage.DeleteAsync(storage.GetVariantKey(photo.StorageKey, candidate.EventId, photo.Id, "thumbnail"), cancellationToken);
                    await storage.DeleteAsync(storage.GetVariantKey(photo.StorageKey, candidate.EventId, photo.Id, "preview-clean"), cancellationToken);
                    await storage.DeleteAsync(storage.GetVariantKey(photo.StorageKey, candidate.EventId, photo.Id, "thumbnail-clean"), cancellationToken);
                }
                await storage.DeleteAsync(photo.StorageKey, cancellationToken);
                db.Photos.Remove(photo);
                await db.SaveChangesAsync(cancellationToken);
                logger.LogInformation("Automatically deleted expired or previously pending photo {PhotoId} from event {EventId}.", photo.Id, candidate.EventId);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Could not fully delete photo {PhotoId} from event {EventId}. It is hidden and will be retried by the next cleanup run.", candidate.Id, candidate.EventId);
            }
        }
    }
}
