using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PhotosFinder.Api.Services;

namespace PhotosFinder.Api.Storage;

public sealed class CloudinaryPhotoStorage(IHttpClientFactory httpClientFactory, CloudinarySettingsStore settingsStore)
{
    private const string Prefix = "cloudinary:";
    private const string VariantPrefix = "cloudinary-variant:";
    private const string StoredVariantPrefix = "cloudinary-stored-variant:";
    private const long MaximumImageBytes = 10 * 1024 * 1024;

    public static bool IsCloudinaryKey(string key) => key.StartsWith(Prefix, StringComparison.Ordinal);

    public static string MakeKey(string publicId, string extension) => $"{Prefix}{publicId}{NormalizeExtension(extension)}";

    public async Task<string?> TestCredentialsAsync(Models.CloudinaryCredentials settings, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.cloudinary.com/v1_1/{Uri.EscapeDataString(settings.CloudName)}/ping");
        var authorization = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{settings.ApiKey}:{settings.ApiSecret}"));
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", authorization);
        using var response = await httpClientFactory.CreateClient(nameof(CloudinaryPhotoStorage)).SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
            return response.StatusCode == System.Net.HttpStatusCode.Unauthorized
                ? "Cloudinary rejected the API key or secret. Check them and try again."
                : $"Could not verify this Cloudinary account (HTTP {(int)response.StatusCode}). Check the cloud name and try again.";
        return null;
    }

    public async Task<string> SaveAsync(string publicId, string extension, Stream contents, CancellationToken cancellationToken)
    {
        var settings = await RequireSettingsAsync(cancellationToken);
        if (contents.CanSeek && contents.Length - contents.Position > MaximumImageBytes)
            throw new InvalidOperationException("Cloudinary Free accepts images up to 10 MB. This photo is larger; reduce its file size and upload it again.");

        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var parameters = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["public_id"] = publicId,
            ["timestamp"] = timestamp
        };
        using var form = new MultipartFormDataContent();
        var fileContent = new StreamContent(contents);
        fileContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(
            NormalizeExtension(extension) == ".png" ? "image/png" : "image/jpeg");
        form.Add(fileContent, "file", $"image{NormalizeExtension(extension)}");
        form.Add(new StringContent(publicId), "public_id");
        form.Add(new StringContent(timestamp), "timestamp");
        form.Add(new StringContent(settings.ApiKey), "api_key");
        form.Add(new StringContent(Sign(parameters, settings.ApiSecret)), "signature");

        using var response = await httpClientFactory.CreateClient(nameof(CloudinaryPhotoStorage)).PostAsync(
            UploadEndpoint(settings.CloudName), form, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw await CreateCloudinaryExceptionAsync(response, cancellationToken);
        return MakeKey(publicId, extension);
    }

    public Task<string> SaveVariantAsync(Guid eventId, Guid photoId, string variant, Stream contents, CancellationToken cancellationToken) =>
        IsVariant(variant)
            ? SaveAsync($"events/{eventId:N}/variants/{photoId:N}-{variant}", ".jpg", contents, cancellationToken)
            : throw new ArgumentOutOfRangeException(nameof(variant));

    public async Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken)
    {
        if (key.StartsWith(StoredVariantPrefix, StringComparison.Ordinal))
        {
            var parts = key[StoredVariantPrefix.Length..].Split(':', 2);
            if (parts.Length != 2 || !IsVariant(parts[0])) throw new ArgumentException("Invalid stored Cloudinary variant key.", nameof(key));
            var (sourceId, _) = ParseKey(parts[1]);
            var path = sourceId.Split('/');
            if (path.Length != 4 || path[0] != "events" || path[2] != "originals") throw new ArgumentException("Invalid source image key for stored variant.", nameof(key));
            var storedSettings = await RequireSettingsAsync(cancellationToken);
            var storedId = $"{path[0]}/{path[1]}/variants/{path[3]}-{parts[0]}";
            var storedUrl = $"https://res.cloudinary.com/{Uri.EscapeDataString(storedSettings.CloudName)}/image/upload/{EscapePublicId(storedId)}.jpg";
            return await DownloadAsync(storedUrl, cancellationToken);
        }
        if (key.StartsWith(VariantPrefix, StringComparison.Ordinal))
        {
            var parts = key[VariantPrefix.Length..].Split(':', 2);
            if (parts.Length != 2 || !IsVariant(parts[0]))
                throw new ArgumentException("Invalid Cloudinary variant key.", nameof(key));
            return await OpenVariantReadAsync(parts[1], parts[0], cancellationToken);
        }
        var (publicId, extension) = ParseKey(key);
        var settings = await RequireSettingsAsync(cancellationToken);
        var url = $"https://res.cloudinary.com/{Uri.EscapeDataString(settings.CloudName)}/image/upload/{EscapePublicId(publicId)}{extension}";
        return await DownloadAsync(url, cancellationToken);
    }

    private async Task<Stream?> OpenVariantReadAsync(string originalKey, string variant, CancellationToken cancellationToken)
    {
        var (publicId, _) = ParseKey(originalKey);
        var settings = await RequireSettingsAsync(cancellationToken);
        var transformation = variant.StartsWith("thumbnail", StringComparison.Ordinal)
            ? "c_fill,w_480,h_320,q_auto,f_jpg"
            : "c_limit,w_1800,h_1800,q_auto,f_jpg";
        var url = $"https://res.cloudinary.com/{Uri.EscapeDataString(settings.CloudName)}/image/upload/{transformation}/{EscapePublicId(publicId)}.jpg";
        return await DownloadAsync(url, cancellationToken);
    }

    private async Task<Stream?> DownloadAsync(string url, CancellationToken cancellationToken)
    {
        var response = await httpClientFactory.CreateClient(nameof(CloudinaryPhotoStorage)).GetAsync(
            url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) { response.Dispose(); return null; }
        if (!response.IsSuccessStatusCode)
        {
            var statusCode = (int)response.StatusCode;
            response.Dispose();
            throw new IOException($"Cloudinary could not provide the stored photo (HTTP {statusCode}).");
        }
        return new ResponseContentStream(response, await response.Content.ReadAsStreamAsync(cancellationToken));
    }

    public async Task DeleteAsync(string key, CancellationToken cancellationToken)
    {
        if (key.StartsWith(VariantPrefix, StringComparison.Ordinal) || key.StartsWith(StoredVariantPrefix, StringComparison.Ordinal))
        {
            var prefixLength = key.StartsWith(StoredVariantPrefix, StringComparison.Ordinal) ? StoredVariantPrefix.Length : VariantPrefix.Length;
            var variantParts = key[prefixLength..].Split(':', 2);
            if (variantParts.Length == 2 && IsVariant(variantParts[0]))
            {
                var (sourceId, _) = ParseKey(variantParts[1]);
                var path = sourceId.Split('/');
                if (path.Length == 4 && path[0] == "events" && path[2] == "originals")
                    await DeleteAssetAsync($"{path[0]}/{path[1]}/variants/{path[3]}-{variantParts[0]}", cancellationToken);
            }
            return;
        }
        var (publicId, _) = ParseKey(key);
        var parts = publicId.Split('/');
        if (parts.Length == 4 && parts[0] == "events" && parts[2] == "originals")
        {
            // Remove variant assets created by earlier PhotosFinder versions when an original is deleted.
            await DeleteAssetAsync($"{parts[0]}/{parts[1]}/variants/{parts[3]}-preview", cancellationToken);
            await DeleteAssetAsync($"{parts[0]}/{parts[1]}/variants/{parts[3]}-thumbnail", cancellationToken);
            await DeleteAssetAsync($"{parts[0]}/{parts[1]}/variants/{parts[3]}-preview-clean", cancellationToken);
            await DeleteAssetAsync($"{parts[0]}/{parts[1]}/variants/{parts[3]}-thumbnail-clean", cancellationToken);
        }
        await DeleteAssetAsync(publicId, cancellationToken);
    }

    private async Task DeleteAssetAsync(string publicId, CancellationToken cancellationToken)
    {
        var settings = await RequireSettingsAsync(cancellationToken);
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var parameters = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["invalidate"] = "true",
            ["public_id"] = publicId,
            ["timestamp"] = timestamp,
            ["type"] = "upload"
        };
        using var form = new MultipartFormDataContent();
        foreach (var (name, value) in parameters) form.Add(new StringContent(value), name);
        form.Add(new StringContent(settings.ApiKey), "api_key");
        form.Add(new StringContent(Sign(parameters, settings.ApiSecret)), "signature");
        using var response = await httpClientFactory.CreateClient(nameof(CloudinaryPhotoStorage)).PostAsync(
            DestroyEndpoint(settings.CloudName), form, cancellationToken);
        if (!response.IsSuccessStatusCode) throw await CreateCloudinaryExceptionAsync(response, cancellationToken);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        if (document.RootElement.TryGetProperty("result", out var result) && result.GetString() is "ok" or "not found") return;
        throw new IOException("Cloudinary did not confirm deletion of the photo.");
    }

    private async Task<Models.CloudinaryCredentials> RequireSettingsAsync(CancellationToken cancellationToken) =>
        await settingsStore.GetAsync(cancellationToken)
        ?? throw new InvalidOperationException("Cloudinary storage is not configured. Ask the Admin to save Cloudinary credentials in Photo controls.");

    private static string UploadEndpoint(string cloudName) => $"https://api.cloudinary.com/v1_1/{Uri.EscapeDataString(cloudName)}/image/upload";
    private static string DestroyEndpoint(string cloudName) => $"https://api.cloudinary.com/v1_1/{Uri.EscapeDataString(cloudName)}/image/destroy";

    private static string Sign(SortedDictionary<string, string> parameters, string secret)
    {
        var canonical = string.Join("&", parameters.Select(pair => $"{pair.Key}={pair.Value}")) + secret;
        return Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    private static string NormalizeExtension(string extension) => extension.ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => ".jpg",
        ".png" => ".png",
        _ => throw new ArgumentException("Cloudinary photos must use JPG or PNG.", nameof(extension))
    };

    public static bool IsSupportedVariant(string variant) => variant is "thumbnail" or "preview" or "thumbnail-clean" or "preview-clean";
    private static bool IsVariant(string variant) => IsSupportedVariant(variant);

    private static (string PublicId, string Extension) ParseKey(string key)
    {
        if (!key.StartsWith(Prefix, StringComparison.Ordinal)) throw new ArgumentException("This is not a Cloudinary storage key.", nameof(key));
        var value = key[Prefix.Length..];
        var extension = value.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? ".png" : ".jpg";
        var publicId = value[..^extension.Length];
        if (string.IsNullOrWhiteSpace(publicId)) throw new ArgumentException("Invalid Cloudinary storage key.", nameof(key));
        return (publicId, extension);
    }

    private static string EscapePublicId(string publicId) => string.Join('/', publicId.Split('/').Select(Uri.EscapeDataString));

    private static async Task<Exception> CreateCloudinaryExceptionAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        string? message = null;
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.TryGetProperty("error", out var error) && error.TryGetProperty("message", out var text))
                message = text.GetString();
        }
        catch (JsonException) { }
        if (string.IsNullOrWhiteSpace(message)) message = "Cloudinary rejected the storage request.";
        return new IOException($"{message} (Cloudinary HTTP {(int)response.StatusCode}).");
    }

    private sealed class ResponseContentStream(HttpResponseMessage response, Stream content) : Stream
    {
        public override bool CanRead => content.CanRead;
        public override bool CanSeek => content.CanSeek;
        public override bool CanWrite => false;
        public override long Length => content.Length;
        public override long Position { get => content.Position; set => content.Position = value; }
        public override void Flush() => content.Flush();
        public override int Read(byte[] buffer, int offset, int count) => content.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => content.ReadAsync(buffer, cancellationToken);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => content.ReadAsync(buffer, offset, count, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => content.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) { content.Dispose(); response.Dispose(); }
            base.Dispose(disposing);
        }
        public override async ValueTask DisposeAsync()
        {
            await content.DisposeAsync();
            response.Dispose();
            GC.SuppressFinalize(this);
        }
    }
}

public sealed class PhotoStorageRouter(
    LocalPhotoStorage local,
    CloudinaryPhotoStorage cloudinary,
    CloudinarySettingsStore settingsStore) : IPhotoStorage
{
    public async Task<string> SaveAsync(Guid eventId, Guid photoId, string extension, Stream contents, CancellationToken cancellationToken)
    {
        var credentials = await settingsStore.GetAsync(cancellationToken);
        if (credentials is null) return await local.SaveAsync(eventId, photoId, extension, contents, cancellationToken);
        return await cloudinary.SaveAsync($"events/{eventId:N}/originals/{photoId:N}", extension, contents, cancellationToken);
    }

    public Task<string> SaveVariantAsync(string originalKey, Guid eventId, Guid photoId, string variant, Stream contents, CancellationToken cancellationToken, bool persist = false)
    {
        var key = GetVariantKey(originalKey, eventId, photoId, variant);
        if (!CloudinaryPhotoStorage.IsCloudinaryKey(key))
            return local.SaveVariantAsync(originalKey, eventId, photoId, variant, contents, cancellationToken, persist);
        return persist
            ? cloudinary.SaveVariantAsync(eventId, photoId, variant, contents, cancellationToken)
            : Task.FromResult(key);
    }

    public string GetVariantKey(string originalKey, Guid eventId, Guid photoId, string variant, bool persisted = false)
    {
        if (!CloudinaryPhotoStorage.IsSupportedVariant(variant)) throw new ArgumentOutOfRangeException(nameof(variant));
        return CloudinaryPhotoStorage.IsCloudinaryKey(originalKey)
            ? $"{(persisted ? "cloudinary-stored-variant:" : "cloudinary-variant:")}{variant}:{originalKey}"
            : $"events/{eventId:N}/variants/{photoId:N}-{variant}.jpg";
    }

    public Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken = default) =>
        CloudinaryPhotoStorage.IsCloudinaryKey(key) || key.StartsWith("cloudinary-variant:", StringComparison.Ordinal) || key.StartsWith("cloudinary-stored-variant:", StringComparison.Ordinal)
            ? cloudinary.OpenReadAsync(key, cancellationToken)
            : local.OpenReadAsync(key, cancellationToken);

    public Task DeleteAsync(string key, CancellationToken cancellationToken = default) =>
        CloudinaryPhotoStorage.IsCloudinaryKey(key) || key.StartsWith("cloudinary-variant:", StringComparison.Ordinal) || key.StartsWith("cloudinary-stored-variant:", StringComparison.Ordinal)
            ? cloudinary.DeleteAsync(key, cancellationToken)
            : local.DeleteAsync(key, cancellationToken);
}
