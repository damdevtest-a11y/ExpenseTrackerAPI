using SkiaSharp;

namespace ExpenseTrackerAPI.Service.Receipts;

public sealed record StoredImage(byte[] Data, int Width, int Height);

public enum ImageProblem
{
    None,
    // Not a JPEG, PNG or WebP image, or a damaged one.
    Unreadable,
    TooManyPixels
}

// Turns an uploaded photo into a small upright JPEG. Re-encoding also drops everything else
// in the file, such as the camera's details and GPS location.
public static class ReceiptImage
{
    public const string ContentType = "image/jpeg";
    public const int MaxStoredBytes = 500 * 1024;

    // A small file can unpack to gigabytes, so the unpacked size is limited too (4 bytes a
    // pixel). JPEG and WebP photos are shrunk while decoding and stay far below this.
    private const long MaxDecodedPixels = 40_000_000;

    // Tried in order until the result is small enough: longest side in pixels, JPEG quality.
    private static readonly (int LongestSide, int Quality)[] Steps =
    {
        (1600, 75), (1600, 60), (1200, 60), (1000, 50), (800, 40)
    };

    public static ImageProblem Process(byte[] upload, out StoredImage? stored)
    {
        stored = null;

        using var data = SKData.CreateCopy(upload);
        using var codec = SKCodec.Create(data);
        if (codec == null || codec.EncodedFormat is not (SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Png or SKEncodedImageFormat.Webp))
            return ImageProblem.Unreadable;

        // At least twice the final size where the format can shrink while decoding.
        var longest = Math.Max(codec.Info.Width, codec.Info.Height);
        var size = codec.GetScaledDimensions(Math.Min(1f, 2f * Steps[0].LongestSide / longest));
        if ((long)size.Width * size.Height > MaxDecodedPixels)
            return ImageProblem.TooManyPixels;

        using var colors = SKColorSpace.CreateSrgb();
        using var decoded = new SKBitmap(new SKImageInfo(size.Width, size.Height, SKImageInfo.PlatformColorType, SKAlphaType.Premul, colors));
        if (codec.GetPixels(decoded.Info, decoded.GetPixels()) != SKCodecResult.Success)
            return ImageProblem.Unreadable;

        decoded.SetImmutable();
        using var image = SKImage.FromBitmap(decoded);

        foreach (var (longestSide, quality) in Steps)
        {
            stored = Encode(image, codec.EncodedOrigin, longestSide, quality);
            if (stored.Data.Length <= MaxStoredBytes)
                break;
        }

        return ImageProblem.None;
    }

    private static StoredImage Encode(SKImage image, SKEncodedOrigin origin, int longestSide, int quality)
    {
        var sideways = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var (uprightWidth, uprightHeight) = sideways ? (image.Height, image.Width) : (image.Width, image.Height);
        var scale = Math.Min(1f, (float)longestSide / Math.Max(uprightWidth, uprightHeight));
        var width = Math.Max(1, (int)MathF.Round(uprightWidth * scale));
        var height = Math.Max(1, (int)MathF.Round(uprightHeight * scale));

        using var colors = SKColorSpace.CreateSrgb();
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKImageInfo.PlatformColorType, SKAlphaType.Premul, colors))
            ?? throw new InvalidOperationException("Couldn't create the image surface.");

        // JPEG has no transparency: see-through areas become white, not black.
        surface.Canvas.Clear(SKColors.White);
        surface.Canvas.Scale((float)width / uprightWidth, (float)height / uprightHeight);
        surface.Canvas.Concat(Upright(origin, image.Width, image.Height));
        surface.Canvas.DrawImage(image, 0, 0, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));

        using var snapshot = surface.Snapshot();
        using var jpeg = snapshot.Encode(SKEncodedImageFormat.Jpeg, quality);
        return new StoredImage(jpeg.ToArray(), width, height);
    }

    // Phones save photos as the sensor saw them plus a note on how to turn them; this applies it.
    private static SKMatrix Upright(SKEncodedOrigin origin, int w, int h) => origin switch
    {
        SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
        SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
        SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
        SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
        SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
        SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
        SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),
        _ => SKMatrix.Identity
    };
}
