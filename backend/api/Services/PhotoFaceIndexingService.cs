using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using PhotosFinder.Api.Data;
using PhotosFinder.Api.Models;
using PhotosFinder.Api.Storage;

namespace PhotosFinder.Api.Services;

public sealed class PhotoFaceIndexingService(
    IServiceScopeFactory scopeFactory,
    FaceIndexProgressTracker progressTracker,
    ILogger<PhotoFaceIndexingService> logger) : BackgroundService
{
    private readonly Channel<(Guid EventId, Guid PhotoId)> _queue = Channel.CreateUnbounded<(Guid, Guid)>(new UnboundedChannelOptions { SingleReader = true });
    private readonly object _gate = new();
    private readonly Dictionary<Guid, int> _remaining = [];
    private readonly HashSet<Guid> _queuedPhotos = [];

    public async Task<int> QueueEventAsync(Guid eventId, CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PhotosFinderDbContext>();
        var photos = await db.Photos.AsNoTracking()
            .Where(photo => photo.EventId == eventId && photo.Event.FaceSearchEnabled &&
                (photo.Status == PhotoStatus.Uploaded || photo.Status == PhotoStatus.FaceIndexFailed ||
                 (photo.Status == PhotoStatus.Indexed && !db.PhotoFaceEmbeddings.Any(face => face.PhotoId == photo.Id))))
            .OrderBy(photo => photo.UploadedAt).Select(photo => photo.Id).ToListAsync(cancellationToken);
        return QueuePhotos(eventId, photos);
    }

    public void QueuePhoto(Guid eventId, Guid photoId) => QueuePhotos(eventId, [photoId]);

    private int QueuePhotos(Guid eventId, IReadOnlyCollection<Guid> photoIds)
    {
        if (photoIds.Count == 0) return 0;
        var queuedCount = 0;
        lock (_gate)
        {
            var uniquePhotoIds = photoIds.Where(_queuedPhotos.Add).ToArray();
            if (uniquePhotoIds.Length == 0) return 0;
            var newlyQueued = uniquePhotoIds.Length;
            queuedCount = newlyQueued;
            var outstanding = _remaining.GetValueOrDefault(eventId);
            if (outstanding == 0)
                progressTracker.TryStart(eventId, newlyQueued);
            else
                progressTracker.AddWork(eventId, newlyQueued);
            _remaining[eventId] = outstanding + newlyQueued;
            foreach (var photoId in uniquePhotoIds) _queue.Writer.TryWrite((eventId, photoId));
        }
        return queuedCount;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<PhotosFinderDbContext>();
            var pending = await db.Photos.AsNoTracking().Where(photo => photo.Event.FaceSearchEnabled && (
                    photo.Status == PhotoStatus.Uploaded || photo.Status == PhotoStatus.FaceIndexFailed ||
                    (photo.Status == PhotoStatus.Indexed && !db.PhotoFaceEmbeddings.Any(face => face.PhotoId == photo.Id))))
                .GroupBy(photo => photo.EventId).Select(group => new { EventId = group.Key, PhotoIds = group.Select(photo => photo.Id).ToList() })
                .ToListAsync(stoppingToken);
            foreach (var eventPhotos in pending) QueuePhotos(eventPhotos.EventId, eventPhotos.PhotoIds);
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            logger.LogError(exception, "Could not restore pending face-indexing work at startup.");
        }

        await foreach (var item in _queue.Reader.ReadAllAsync(stoppingToken))
        {
            var foundFaces = 0;
            var failed = false;
            string? lastError = null;
            var retryDelays = new[] { TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30) };
            try
            {
                for (var attempt = 0; attempt <= retryDelays.Length; attempt++)
                {
                    try
                    {
                        foundFaces = await IndexPhotoAsync(item.EventId, item.PhotoId, stoppingToken);
                        lastError = null;
                        break;
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
                    catch (Exception exception)
                    {
                        lastError = exception.Message;
                        if (attempt < retryDelays.Length && IsRetryable(exception, stoppingToken))
                        {
                            logger.LogInformation(exception, "Face-index attempt {Attempt} failed for photo {PhotoId}; retrying after {DelaySeconds} seconds.", attempt + 1, item.PhotoId, retryDelays[attempt].TotalSeconds);
                            await Task.Delay(retryDelays[attempt], stoppingToken);
                            continue;
                        }

                        failed = true;
                        logger.LogWarning(exception, "Automatic face indexing failed for photo {PhotoId} in event {EventId} after {Attempts} attempts.", item.PhotoId, item.EventId, attempt + 1);
                        await MarkPhotoIndexFailedAsync(item.EventId, item.PhotoId, stoppingToken);
                        break;
                    }
                }
            }
            finally
            {
                lock (_gate)
                {
                    progressTracker.RecordPhoto(item.EventId, foundFaces, failed, lastError);
                    _queuedPhotos.Remove(item.PhotoId);
                    var left = Math.Max(0, _remaining.GetValueOrDefault(item.EventId) - 1);
                    if (left == 0) { _remaining.Remove(item.EventId); progressTracker.Complete(item.EventId); }
                    else _remaining[item.EventId] = left;
                }
            }
        }
    }

    private async Task<int> IndexPhotoAsync(Guid eventId, Guid photoId, CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PhotosFinderDbContext>();
        var storage = scope.ServiceProvider.GetRequiredService<IPhotoStorage>();
        var ai = scope.ServiceProvider.GetRequiredService<FaceAiClient>();
        var photo = await db.Photos.Include(value => value.Event).SingleOrDefaultAsync(value => value.Id == photoId && value.EventId == eventId, cancellationToken);
        if (photo is null || photo.Status == PhotoStatus.DeletionPending || !photo.Event.FaceSearchEnabled) return 0;
        await using var source = await storage.OpenReadAsync(photo.StorageKey, cancellationToken);
        if (source is null) throw new IOException("The stored original image could not be found.");
        using var buffer = new MemoryStream();
        await source.CopyToAsync(buffer, cancellationToken);
        var vectors = await ai.GetEmbeddingsAsync(buffer.ToArray(), cancellationToken);
        if (!await db.Events.AsNoTracking().AnyAsync(value => value.Id == eventId && value.FaceSearchEnabled, cancellationToken) || photo.Status == PhotoStatus.DeletionPending)
        {
            db.PhotoFaceEmbeddings.RemoveRange(await db.PhotoFaceEmbeddings.Where(face => face.PhotoId == photoId).ToListAsync(cancellationToken));
            photo.Status = PhotoStatus.Uploaded;
            photo.IndexedAt = null;
            await db.SaveChangesAsync(cancellationToken);
            return 0;
        }
        var oldFaces = await db.PhotoFaceEmbeddings.Where(face => face.PhotoId == photo.Id).ToListAsync(cancellationToken);
        db.PhotoFaceEmbeddings.RemoveRange(oldFaces);
        for (var index = 0; index < vectors.Length; index++)
            db.PhotoFaceEmbeddings.Add(new PhotoFaceEmbedding { Id = Guid.NewGuid(), PhotoId = photo.Id, FaceIndex = index, Vector = vectors[index], CreatedAt = DateTimeOffset.UtcNow });
        photo.Status = PhotoStatus.Indexed;
        photo.IndexedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        return vectors.Length;
    }

    private async Task MarkPhotoIndexFailedAsync(Guid eventId, Guid photoId, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<PhotosFinderDbContext>();
            var photo = await db.Photos.SingleOrDefaultAsync(value => value.Id == photoId && value.EventId == eventId, cancellationToken);
            if (photo is not null && photo.Status != PhotoStatus.DeletionPending) { photo.Status = PhotoStatus.FaceIndexFailed; await db.SaveChangesAsync(cancellationToken); }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception) { logger.LogWarning(exception, "Could not save face-index failure status for photo {PhotoId}.", photoId); }
    }

    private static bool IsRetryable(Exception exception, CancellationToken cancellationToken) => exception switch
    {
        FaceAiException faceAi => faceAi.StatusCode is 408 or 429 || faceAi.StatusCode >= 500,
        HttpRequestException => true,
        TimeoutException => true,
        TaskCanceledException => !cancellationToken.IsCancellationRequested,
        _ => false
    };
}
