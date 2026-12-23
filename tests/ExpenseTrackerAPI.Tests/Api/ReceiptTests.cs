using System.Net;
using System.Net.Http.Headers;
using System.Text;
using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Service.Receipts;
using ExpenseTrackerAPI.Tests.Support;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;

namespace ExpenseTrackerAPI.Tests.Api;

public sealed class ReceiptTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    public static Task<Reply<ReceiptResponse>> UploadAsync(ApiClient user, Guid expenseId, byte[] file, string field = "file")
    {
        var part = new ByteArrayContent(file);
        part.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        return user.SendContentAsync<ReceiptResponse>(HttpMethod.Put, $"expenses/{expenseId}/receipt", new MultipartFormDataContent { { part, field, "photo.jpg" } });
    }

    public static byte[] Png(int width, int height) => Draw(width, height, SKEncodedImageFormat.Png, canvas => canvas.Clear(SKColors.SeaGreen));

    private static byte[] Draw(int width, int height, SKEncodedImageFormat format, Action<SKCanvas> draw)
    {
        using var bitmap = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bitmap))
            draw(canvas);
        using var data = bitmap.Encode(format, 90);
        return data.ToArray();
    }

    // Random coloured blocks and text: much harder to compress than a real receipt.
    private static byte[] BusyPhoto(int width, int height) => Draw(width, height, SKEncodedImageFormat.Png, canvas =>
    {
        var random = new Random(1);
        using var paint = new SKPaint();
        for (var y = 0; y < height; y += 10)
            for (var x = 0; x < width; x += 10)
            {
                paint.Color = new SKColor((uint)random.Next() | 0xFF000000);
                canvas.DrawRect(x, y, 10, 10, paint);
            }
    });

    // Adds camera details to a JPEG: an orientation and some text where a phone would put the GPS position.
    private static byte[] WithExif(byte[] jpeg, ushort orientation, string secret)
    {
        var text = Encoding.ASCII.GetBytes(secret + "\0");
        using var exif = new MemoryStream();
        using var writer = new BinaryWriter(exif);
        writer.Write("Exif\0\0"u8);
        writer.Write("II*\0"u8);
        writer.Write(8u);
        writer.Write((ushort)2);
        writer.Write((ushort)0x010E); writer.Write((ushort)2); writer.Write((uint)text.Length); writer.Write(38u);
        writer.Write((ushort)0x0112); writer.Write((ushort)3); writer.Write(1u); writer.Write((uint)orientation);
        writer.Write(0u);
        writer.Write(text);
        var body = exif.ToArray();
        var length = body.Length + 2;
        return [.. jpeg[..2], 0xFF, 0xE1, (byte)(length >> 8), (byte)length, .. body, .. jpeg[2..]];
    }

    private static async Task<byte[]> DownloadAsync(ApiClient user, Guid expenseId)
    {
        using var response = await user.GetFileAsync($"expenses/{expenseId}/receipt");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/jpeg", response.Content.Headers.ContentType!.MediaType);
        return await response.Content.ReadAsByteArrayAsync();
    }

    [Fact]
    public async Task A_large_photo_is_stored_small()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var expense = await user.SpendAsync(100);
        Assert.False(expense.HasReceipt);

        var stored = (await UploadAsync(user, expense.Id, BusyPhoto(4000, 3000))).Expect(HttpStatusCode.OK).Data;

        Assert.InRange(stored.SizeBytes, 1, 500 * 1024);
        Assert.InRange(stored.Width, 800, 1600);
        Assert.Equal(4.0 / 3, (double)stored.Width / stored.Height, 2);
        var photo = await DownloadAsync(user, expense.Id);
        Assert.Equal(stored.SizeBytes, photo.Length);
        Assert.Equal(new byte[] { 0xFF, 0xD8, 0xFF }, photo[..3]);

        Assert.True((await user.GetAsync<ExpenseResponse>($"expenses/{expense.Id}")).Data.HasReceipt);
        Assert.True((await user.GetAsync<PagedResult<ExpenseResponse>>("expenses")).Data.Items.Single().HasReceipt);
        Assert.True((await user.GetAsync<DailyExpensesResponse>($"expenses/daily?date={expense.Date:yyyy-MM-dd}")).Data.Items.Single().HasReceipt);
    }

    // The top-left corner of the upright photo is red. For each way a phone can store it, this
    // is where that corner is in the stored pixels.
    [Theory]
    [InlineData(1, false, false, false)]
    [InlineData(2, false, true, false)]
    [InlineData(3, false, true, true)]
    [InlineData(4, false, false, true)]
    [InlineData(5, true, false, false)]
    [InlineData(6, true, false, true)]
    [InlineData(7, true, true, true)]
    [InlineData(8, true, true, false)]
    public async Task The_photo_is_turned_upright_and_its_metadata_dropped(ushort orientation, bool sideways, bool right, bool bottom)
    {
        const string secret = "GPS 6.5244N 3.3792E";
        var user = await ApiClient.RegisterAsync(factory);
        var expense = await user.SpendAsync(100);
        var pixels = Draw(400, 200, SKEncodedImageFormat.Jpeg, canvas =>
        {
            canvas.Clear(SKColors.Blue);
            using var red = new SKPaint { Color = SKColors.Red };
            canvas.DrawRect(right ? 320 : 0, bottom ? 120 : 0, 80, 80, red);
        });
        var upload = WithExif(pixels, orientation, secret);
        Assert.Contains(secret, Encoding.Latin1.GetString(upload));

        var stored = (await UploadAsync(user, expense.Id, upload)).Expect(HttpStatusCode.OK).Data;

        Assert.Equal(sideways ? (200, 400) : (400, 200), (stored.Width, stored.Height));
        var photo = await DownloadAsync(user, expense.Id);
        Assert.DoesNotContain("Exif", Encoding.Latin1.GetString(photo));
        Assert.DoesNotContain("GPS", Encoding.Latin1.GetString(photo));
        using var upright = SKBitmap.Decode(photo);
        var corner = upright.GetPixel(20, 20);
        Assert.True(corner.Red > 200 && corner.Blue < 60, $"Top-left is {corner}");
        var opposite = upright.GetPixel(stored.Width - 20, stored.Height - 20);
        Assert.True(opposite.Blue > 200 && opposite.Red < 60, $"Bottom-right is {opposite}");
    }

    [Fact]
    public async Task Files_that_are_not_photos_are_refused()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var expense = await user.SpendAsync(100);
        var whole = Draw(600, 400, SKEncodedImageFormat.Jpeg, canvas => canvas.Clear(SKColors.Orange));
        var heic = new byte[] { 0, 0, 0, 24, 0x66, 0x74, 0x79, 0x70, 0x68, 0x65, 0x69, 0x63, 0, 0, 0, 0, 0x6D, 0x69, 0x66, 0x31, 0x68, 0x65, 0x69, 0x63 };

        foreach (var file in new[] { "%PDF-1.7 not a photo"u8.ToArray(), "hello"u8.ToArray(), heic, "GIF89a"u8.ToArray(), whole[..(whole.Length / 2)] })
            Assert.Equal(ReceiptService.UnsupportedPhoto, (await UploadAsync(user, expense.Id, file)).Expect(HttpStatusCode.UnsupportedMediaType).Body.Message);

        (await UploadAsync(user, expense.Id, Png(10, 10), field: "wrong")).Expect(HttpStatusCode.BadRequest);
        (await UploadAsync(user, expense.Id, new byte[10 * 1024 * 1024 + 1])).Expect(HttpStatusCode.RequestEntityTooLarge);
        (await UploadAsync(user, expense.Id, new byte[11 * 1024 * 1024])).Expect(HttpStatusCode.RequestEntityTooLarge);
        Assert.False((await user.GetAsync<ExpenseResponse>($"expenses/{expense.Id}")).Data.HasReceipt);
    }

    [Fact]
    public void A_small_file_with_a_huge_picture_is_refused()
    {
        // Only the size in the PNG header matters: nothing this large is ever unpacked.
        var png = Png(1, 1);
        foreach (var offset in new[] { 16, 20 })
            (png[offset], png[offset + 1], png[offset + 2], png[offset + 3]) = (0, 0, 0x75, 0x30);
        var crc = Crc32(png.AsSpan(12, 17));
        (png[29], png[30], png[31], png[32]) = ((byte)(crc >> 24), (byte)(crc >> 16), (byte)(crc >> 8), (byte)crc);
        Assert.Equal(ImageProblem.TooManyPixels, ReceiptImage.Process(png, out _));
    }

    private static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        var crc = uint.MaxValue;
        foreach (var b in bytes)
        {
            crc ^= b;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
        }

        return ~crc;
    }

    [Fact]
    public async Task See_through_areas_become_white_and_webp_works()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var expense = await user.SpendAsync(100);
        await UploadAsync(user, expense.Id, Draw(100, 100, SKEncodedImageFormat.Webp, canvas => canvas.Clear(SKColors.Transparent)));
        using var photo = SKBitmap.Decode(await DownloadAsync(user, expense.Id));
        Assert.True(photo.GetPixel(50, 50) is { Red: > 250, Green: > 250, Blue: > 250 });
    }

    [Fact]
    public async Task A_new_upload_replaces_the_old_one_and_deleting_removes_it()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var expense = await user.SpendAsync(100);
        await UploadAsync(user, expense.Id, Png(40, 30));
        Assert.Equal(50, (await UploadAsync(user, expense.Id, Png(50, 30))).Data.Width);
        await using var db = factory.NewDb(user.WorkspaceId, user.UserId);
        Assert.Equal(1, await db.Receipts.CountAsync());

        (await user.DeleteAsync<bool>($"expenses/{expense.Id}/receipt")).Expect(HttpStatusCode.OK);
        (await user.DeleteAsync<bool>($"expenses/{expense.Id}/receipt")).Expect(HttpStatusCode.NotFound);
        (await user.GetAsync<object>($"expenses/{expense.Id}/receipt")).Expect(HttpStatusCode.NotFound);

        await UploadAsync(user, expense.Id, Png(40, 30));
        (await user.DeleteAsync<bool>($"expenses/{expense.Id}")).Expect(HttpStatusCode.OK);
        Assert.Equal(0, await db.Receipts.CountAsync());
    }

    [Fact]
    public async Task Another_workspace_cannot_reach_a_receipt()
    {
        var alice = await ApiClient.RegisterAsync(factory);
        var bob = await ApiClient.RegisterAsync(factory);
        var hers = await alice.SpendAsync(100);
        await UploadAsync(alice, hers.Id, Png(40, 30));

        (await bob.GetAsync<object>($"expenses/{hers.Id}/receipt")).Expect(HttpStatusCode.NotFound);
        (await UploadAsync(bob, hers.Id, Png(10, 10))).Expect(HttpStatusCode.NotFound);
        (await bob.DeleteAsync<bool>($"expenses/{hers.Id}/receipt")).Expect(HttpStatusCode.NotFound);
        Assert.NotEmpty(await DownloadAsync(alice, hers.Id));
    }
}
