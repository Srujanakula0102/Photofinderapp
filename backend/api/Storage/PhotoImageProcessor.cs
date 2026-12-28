using SkiaSharp;

namespace PhotosFinder.Api.Storage;

public sealed class PhotoImageProcessor
{
    public (byte[] Thumbnail, byte[] Preview, int Width, int Height) CreateVariants(
        byte[] source, CancellationToken cancellationToken, byte[]? watermarkLogo = null,
        string watermarkSize = "medium", string watermarkPosition = "bottom-right", int watermarkOpacity = 80)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var bitmap = SKBitmap.Decode(source) ?? throw new InvalidDataException("The image could not be decoded.");
        if (bitmap.Width < 1 || bitmap.Height < 1 || (long)bitmap.Width * bitmap.Height > 100_000_000)
            throw new InvalidDataException("The image dimensions are not supported.");

        var thumbnail = ResizeAndEncode(bitmap, 480, 78, cancellationToken);
        var preview = ResizeAndEncode(bitmap, 1800, 84, cancellationToken);
        if (watermarkLogo is { Length: > 0 })
        {
            thumbnail = ApplyWatermark(thumbnail, watermarkLogo, watermarkSize, watermarkPosition, watermarkOpacity, cancellationToken);
            preview = ApplyWatermark(preview, watermarkLogo, watermarkSize, watermarkPosition, watermarkOpacity, cancellationToken);
        }
        return (thumbnail, preview, bitmap.Width, bitmap.Height);
    }

    public byte[] ApplyWatermark(byte[] source, byte[] logoBytes, string size, string position, int opacity, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var photo = SKBitmap.Decode(source) ?? throw new InvalidDataException("The photo could not be decoded for watermarking.");
        using var logo = SKBitmap.Decode(logoBytes) ?? throw new InvalidDataException("The event watermark logo could not be decoded.");
        if (photo.Width < 1 || photo.Height < 1 || logo.Width < 1 || logo.Height < 1)
            throw new InvalidDataException("The photo or watermark logo has invalid dimensions.");

        var fraction = size switch { "small" => 0.12, "large" => 0.28, _ => 0.20 };
        var padding = Math.Max(8, (int)(Math.Min(photo.Width, photo.Height) * 0.035));
        var targetWidth = Math.Max(1, (int)(Math.Min(photo.Width, photo.Height) * fraction));
        var scale = Math.Min(1d, (double)targetWidth / logo.Width);
        var width = Math.Max(1, (int)(logo.Width * scale));
        var height = Math.Max(1, (int)(logo.Height * scale));
        var left = position.EndsWith("left", StringComparison.Ordinal) ? padding : photo.Width - width - padding;
        var top = position.StartsWith("top", StringComparison.Ordinal) ? padding : photo.Height - height - padding;

        using var canvas = new SKCanvas(photo);
        var alpha = (byte)Math.Round(Math.Clamp(opacity, 0, 100) * 255d / 100d);
        using var paint = new SKPaint { Color = new SKColor(255, 255, 255, alpha), IsAntialias = true };
        canvas.DrawBitmap(logo, new SKRect(left, top, left + width, top + height), paint);
        canvas.Flush();
        using var image = SKImage.FromBitmap(photo);
        using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, 90)
            ?? throw new InvalidDataException("The watermarked photo could not be encoded.");
        return encoded.ToArray();
    }

    private static byte[] ResizeAndEncode(SKBitmap source, int maxEdge, int quality, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var scale = Math.Min(1d, (double)maxEdge / Math.Max(source.Width, source.Height));
        var width = Math.Max(1, (int)Math.Round(source.Width * scale));
        var height = Math.Max(1, (int)Math.Round(source.Height * scale));
        using var resized = source.Resize(new SKImageInfo(width, height), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear))
            ?? throw new InvalidDataException("The image could not be resized.");
        using var image = SKImage.FromBitmap(resized);
        using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, quality)
            ?? throw new InvalidDataException("The image could not be encoded.");
        return encoded.ToArray();
    }
}
