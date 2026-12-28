using System.Collections.Concurrent;

namespace PhotosFinder.Api.Services;

public sealed record FaceIndexProgress(bool Running, int TotalPhotos, int ProcessedPhotos, int PhotosWithFaces, int FacesFound, int FailedPhotos, string? LastError = null);

public sealed class FaceIndexProgressTracker
{
    private readonly ConcurrentDictionary<Guid, FaceIndexProgress> _events = new();

    public bool TryStart(Guid eventId, int totalPhotos)
    {
        var next = new FaceIndexProgress(true, totalPhotos, 0, 0, 0, 0);
        while (true)
        {
            if (!_events.TryGetValue(eventId, out var current))
            {
                if (_events.TryAdd(eventId, next)) return true;
                continue;
            }
            if (current.Running || !_events.TryUpdate(eventId, next, current)) return false;
            return true;
        }
    }

    public FaceIndexProgress? Get(Guid eventId) => _events.TryGetValue(eventId, out var progress) ? progress : null;

    public void Update(Guid eventId, Func<FaceIndexProgress, FaceIndexProgress> update) =>
        _events.AddOrUpdate(eventId, _ => throw new InvalidOperationException("Face indexing was not started."), (_, current) => update(current));

    public void AddWork(Guid eventId, int count) => Update(eventId, progress => progress with { Running = true, TotalPhotos = progress.TotalPhotos + count });

    public void RecordPhoto(Guid eventId, int facesFound, bool failed, string? error) => Update(eventId, progress => progress with
    {
        ProcessedPhotos = progress.ProcessedPhotos + 1,
        PhotosWithFaces = progress.PhotosWithFaces + (facesFound > 0 ? 1 : 0),
        FacesFound = progress.FacesFound + facesFound,
        FailedPhotos = progress.FailedPhotos + (failed ? 1 : 0),
        LastError = error ?? progress.LastError
    });

    public void Complete(Guid eventId) => Update(eventId, progress => progress with { Running = false });
}
