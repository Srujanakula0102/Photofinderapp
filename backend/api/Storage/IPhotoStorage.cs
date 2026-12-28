namespace PhotosFinder.Api.Storage;

public interface IPhotoStorage
{
    Task<string> SaveAsync(Guid eventId, Guid photoId, string extension, Stream contents, CancellationToken cancellationToken);
    Task<string> SaveVariantAsync(string originalKey, Guid eventId, Guid photoId, string variant, Stream contents, CancellationToken cancellationToken, bool persist = false);
    string GetVariantKey(string originalKey, Guid eventId, Guid photoId, string variant, bool persisted = false);
    Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken = default);
    Task DeleteAsync(string key, CancellationToken cancellationToken = default);
}
