namespace PhotosFinder.Api.Storage;

/// <summary>Local-only storage adapter. Replace with an S3-compatible implementation before deployment.</summary>
public sealed class LocalPhotoStorage(IWebHostEnvironment environment, IConfiguration configuration) : IPhotoStorage
{
    private string Root => Path.GetFullPath(configuration["Storage:LocalRoot"] ?? Path.Combine(environment.ContentRootPath, "uploads"));

    public async Task<string> SaveAsync(Guid eventId, Guid photoId, string extension, Stream contents, CancellationToken cancellationToken)
    {
        var key = $"events/{eventId:N}/originals/{photoId:N}{extension}";
        var destination = GetPath(key);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await contents.CopyToAsync(output, cancellationToken);
        return key;
    }

    public async Task<string> SaveVariantAsync(string originalKey, Guid eventId, Guid photoId, string variant, Stream contents, CancellationToken cancellationToken, bool persist = false)
    {
        if (!IsVariant(variant)) throw new ArgumentOutOfRangeException(nameof(variant));
        var key = $"events/{eventId:N}/variants/{photoId:N}-{variant}.jpg";
        var destination = GetPath(key);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await contents.CopyToAsync(output, cancellationToken);
        return key;
    }

    public string GetVariantKey(string originalKey, Guid eventId, Guid photoId, string variant, bool persisted = false) =>
        $"events/{eventId:N}/variants/{photoId:N}-{ValidateVariant(variant)}.jpg";

    public Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken = default)
    {
        var path = GetPath(key);
        Stream? result = File.Exists(path)
            ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true)
            : null;
        return Task.FromResult(result);
    }

    public Task DeleteAsync(string key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = GetPath(key);
        if (File.Exists(path)) File.Delete(path);
        return Task.CompletedTask;
    }

    private string GetPath(string key)
    {
        var safeKey = key.Replace('/', Path.DirectorySeparatorChar);
        var path = Path.GetFullPath(Path.Combine(Root, safeKey));
        if (!path.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Invalid storage key.");
        return path;
    }

    private static string ValidateVariant(string variant) => IsVariant(variant) ? variant : throw new ArgumentOutOfRangeException(nameof(variant));
    private static bool IsVariant(string variant) => variant is "thumbnail" or "preview" or "thumbnail-clean" or "preview-clean";
}
