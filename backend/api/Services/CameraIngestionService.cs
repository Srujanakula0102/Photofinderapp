using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using PhotosFinder.Api.Data;
using PhotosFinder.Api.Hubs;
using PhotosFinder.Api.Models;
using PhotosFinder.Api.Storage;

namespace PhotosFinder.Api.Services;

public sealed class CameraIngestionService(
    IConfiguration configuration,
    IWebHostEnvironment environment,
    IServiceScopeFactory scopeFactory,
    PhotoImageProcessor imageProcessor,
    IPhotoStorage storage,
    IHubContext<EventHub> eventHub,
    PhotoFaceIndexingService faceIndexer,
    PhotoStorageCleanupReporter cleanupReporter,
    CloudinarySettingsStore cloudinarySettings,
    ILogger<CameraIngestionService> logger) : BackgroundService
{
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<string, (long Length, DateTime LastWrite, int StableChecks)> _observed = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _completedButNotMoved = new(StringComparer.OrdinalIgnoreCase);
    private Guid? _eventId;
    private Guid? _positionId;
    private string? _eventName;
    private string? _positionName;
    private bool _enabled;
    private string? _lastError;
    private string? _lastFile;
    private int _uploaded;
    private int _failed;

    public string FolderPath
    {
        get
        {
            var configuredPath = configuration["CameraIngestion:FolderPath"] ?? "camera-inbox";
            return Path.GetFullPath(Path.IsPathRooted(configuredPath) ? configuredPath : Path.Combine(environment.ContentRootPath, configuredPath));
        }
    }

    public object GetStatus()
    {
        lock (_gate)
            return new
            {
                configured = true,
                folderPath = FolderPath,
                enabled = _enabled,
                eventId = _eventId,
                positionId = _positionId,
                eventName = _eventName,
                positionName = _positionName,
                uploaded = _uploaded,
                failed = _failed,
                lastFile = _lastFile,
                lastError = _lastError
            };
    }

    public void StartWatching(Guid eventId, Guid positionId, string eventName, string positionName)
    {
        Directory.CreateDirectory(FolderPath);
        Directory.CreateDirectory(Path.Combine(FolderPath, "Processed"));
        Directory.CreateDirectory(Path.Combine(FolderPath, "Failed"));
        lock (_gate)
        {
            _eventId = eventId;
            _positionId = positionId;
            _eventName = eventName;
            _positionName = positionName;
            _lastError = null;
            _enabled = true;
        }
    }

    public void StopWatching()
    {
        lock (_gate) _enabled = false;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            Directory.CreateDirectory(FolderPath);
            Directory.CreateDirectory(Path.Combine(FolderPath, "Processed"));
            Directory.CreateDirectory(Path.Combine(FolderPath, "Failed"));
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Could not create the camera inbox folder {FolderPath}", FolderPath);
            SetError($"Cannot access camera inbox folder: {exception.Message}");
        }

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            Guid? eventId;
            Guid? positionId;
            lock (_gate)
            {
                if (!_enabled) continue;
                eventId = _eventId;
                positionId = _positionId;
            }
            if (eventId is null || positionId is null) continue;

            try
            {
                foreach (var filePath in Directory.EnumerateFiles(FolderPath, "*", SearchOption.TopDirectoryOnly))
                {
                    if (Path.GetExtension(filePath).ToLowerInvariant() is not (".jpg" or ".jpeg" or ".png")) continue;
                    if (_completedButNotMoved.ContainsKey(filePath)) continue;
                    if (stoppingToken.IsCancellationRequested) break;
                    var info = new FileInfo(filePath);
                    var snapshot = (info.Length, info.LastWriteTimeUtc);
                    var current = _observed.AddOrUpdate(filePath, (snapshot.Length, snapshot.LastWriteTimeUtc, 1), (_, previous) =>
                        previous.Length == snapshot.Length && previous.LastWrite == snapshot.LastWriteTimeUtc
                            ? (previous.Length, previous.LastWrite, previous.StableChecks + 1)
                            : (snapshot.Length, snapshot.LastWriteTimeUtc, 1));
                    if (current.StableChecks < 2) continue;

                    _observed.TryRemove(filePath, out _);
                    await ProcessFileAsync(filePath, eventId.Value, positionId.Value, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception)
            {
                logger.LogError(exception, "Camera inbox scan failed for {FolderPath}", FolderPath);
                SetError($"Could not scan camera inbox: {exception.Message}");
            }
        }
    }

    private async Task ProcessFileAsync(string filePath, Guid eventId, Guid positionId, CancellationToken cancellationToken)
    {
        var fileName = Path.GetFileName(filePath);
        var photoSaved = false;
        try
        {
            byte[] contents;
            FileStream stream;
            try { stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.None); }
            catch (IOException)
            {
                var info = new FileInfo(filePath);
                _observed[filePath] = (info.Length, info.LastWriteTimeUtc, 1);
                return;
            }
            var cloudinaryConfigured = await cloudinarySettings.GetAsync(cancellationToken) is not null;
            await using (stream)
            {
                if (stream.Length == 0 || stream.Length > 25 * 1024 * 1024)
                    throw new InvalidDataException("Camera files must be non-empty and 25 MB or smaller.");
                if (cloudinaryConfigured && stream.Length > 10 * 1024 * 1024)
                    throw new InvalidDataException("Cloudinary Free accepts images up to 10 MB. Resize this camera image before upload.");
                using var buffer = new MemoryStream();
                await stream.CopyToAsync(buffer, cancellationToken);
                contents = buffer.ToArray();
            }

            var signature = contents.AsSpan(0, Math.Min(contents.Length, 8));
            var isPng = signature.Length == 8 && signature.SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
            var isJpeg = signature.Length >= 3 && signature[0] == 0xff && signature[1] == 0xd8 && signature[2] == 0xff;
            var detected = isPng ? (Extension: ".png", ContentType: "image/png") : isJpeg ? (Extension: ".jpg", ContentType: "image/jpeg") : ((string Extension, string ContentType)?)null;
            if (detected is null) throw new InvalidDataException("The file contents are not a valid JPG or PNG image.");

            var hash = Convert.ToHexString(SHA256.HashData(contents));
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<PhotosFinderDbContext>();
            var position = await db.Positions.AsNoTracking()
                .Where(item => item.Id == positionId && item.EventId == eventId)
                .Select(item => new
                {
                    item.Id, item.Name, item.Event.PublicToken, item.Event.WatermarkEnabled,
                    item.Event.LogoUrl, item.Event.WatermarkSize, item.Event.WatermarkPosition,
                    item.Event.FaceSearchEnabled
                })
                .SingleOrDefaultAsync(cancellationToken);
            if (position is null) throw new InvalidOperationException("The selected event position no longer exists.");
            if (await db.Photos.AnyAsync(photo => photo.EventId == eventId && photo.Sha256 == hash, cancellationToken))
                throw new InvalidDataException("This photo has already been uploaded to the selected event.");

            if (position.WatermarkEnabled)
            {
                if (position.LogoUrl is null) throw new InvalidOperationException("Watermarking is enabled but this event has no logo.");
                await using var logoStream = await storage.OpenReadAsync(position.LogoUrl, cancellationToken);
                if (logoStream is null) throw new IOException("The event watermark logo could not be loaded from photo storage.");
            }
            var variants = imageProcessor.CreateVariants(contents, cancellationToken);
            if (cloudinaryConfigured && (long)variants.Width * variants.Height > 25_000_000)
                throw new InvalidDataException("Cloudinary Free accepts images up to 25 megapixels. Resize this camera image before upload.");

            var photoId = Guid.NewGuid();
            string? storageKey = null;
            var expectedStorageKey = cloudinaryConfigured
                ? CloudinaryPhotoStorage.MakeKey($"events/{eventId:N}/originals/{photoId:N}", detected.Value.Extension)
                : $"events/{eventId:N}/originals/{photoId:N}{detected.Value.Extension}";
            try
            {
                storageKey = expectedStorageKey;
                await using var original = new MemoryStream(contents, writable: false);
                storageKey = await storage.SaveAsync(eventId, photoId, detected.Value.Extension, original, cancellationToken);
                await using (var thumbnail = new MemoryStream(variants.Thumbnail, writable: false))
                    await storage.SaveVariantAsync(storageKey, eventId, photoId, "thumbnail-clean", thumbnail, cancellationToken);
                await using (var preview = new MemoryStream(variants.Preview, writable: false))
                    await storage.SaveVariantAsync(storageKey, eventId, photoId, "preview-clean", preview, cancellationToken);
                var uploadedAt = DateTimeOffset.UtcNow;
                var photo = new Photo
                {
                    Id = photoId, EventId = eventId, PositionId = positionId, FileName = fileName,
                    Sha256 = hash, StorageKey = storageKey, ContentType = detected.Value.ContentType,
                    Width = variants.Width, Height = variants.Height, Status = PhotoStatus.Uploaded, UploadedAt = uploadedAt
                };
                db.Photos.Add(photo);
                await db.SaveChangesAsync(cancellationToken);
                photoSaved = true;
                if (position.FaceSearchEnabled) faceIndexer.QueuePhoto(eventId, photoId);
                var eventPhoto = new
                {
                    photo.Id, photo.FileName, Position = position.Name, photo.UploadedAt,
                    Url = $"/api/public/e/{position.PublicToken}/photos/{photoId}/original",
                    ThumbnailUrl = $"/api/public/e/{position.PublicToken}/photos/{photoId}/thumbnail",
                    PreviewUrl = $"/api/public/e/{position.PublicToken}/photos/{photoId}/preview"
                };
                try { await eventHub.Clients.Group(EventHub.GroupName(eventId)).SendAsync("PhotoAdded", eventPhoto, cancellationToken); }
                catch (Exception exception) { logger.LogWarning(exception, "Could not broadcast camera photo {FileName}; guests can refresh to see it", fileName); }
            }
            catch
            {
                await cleanupReporter.CleanPartialUploadAsync(eventId, photoId, fileName,
                [storageKey ?? expectedStorageKey,
                    storage.GetVariantKey(storageKey ?? expectedStorageKey, eventId, photoId, "thumbnail"),
                    storage.GetVariantKey(storageKey ?? expectedStorageKey, eventId, photoId, "preview"),
                    storage.GetVariantKey(storageKey ?? expectedStorageKey, eventId, photoId, "thumbnail-clean"),
                    storage.GetVariantKey(storageKey ?? expectedStorageKey, eventId, photoId, "preview-clean")
                ]);
                throw;
            }

            MoveOutOfInbox(filePath, "Processed");
            lock (_gate) { _uploaded++; _lastFile = fileName; _lastError = null; }
            logger.LogInformation("Camera photo {FileName} uploaded to event {EventId}, position {PositionId}", fileName, eventId, positionId);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Camera photo {FileName} failed ingestion", fileName);
            if (photoSaved)
            {
                _completedButNotMoved[filePath] = 0;
                lock (_gate) { _uploaded++; _lastFile = fileName; _lastError = $"{fileName} was uploaded, but the backend could not move its source file to Processed: {exception.Message}. Remove it from the inbox to avoid a duplicate retry."; }
                return;
            }
            lock (_gate) { _failed++; _lastFile = fileName; _lastError = $"{fileName}: {exception.Message}"; }
            try { MoveOutOfInbox(filePath, "Failed"); }
            catch (Exception moveException) { logger.LogError(moveException, "Could not move failed camera photo {FileName}", fileName); }
        }
    }

    private void MoveOutOfInbox(string sourcePath, string folder)
    {
        var destinationFolder = Path.Combine(FolderPath, folder);
        Directory.CreateDirectory(destinationFolder);
        var destination = Path.Combine(destinationFolder, $"{DateTime.UtcNow:yyyyMMddHHmmssfff}-{Guid.NewGuid():N}-{Path.GetFileName(sourcePath)}");
        File.Move(sourcePath, destination);
    }

    private void SetError(string message)
    {
        lock (_gate) _lastError = message;
    }
}
