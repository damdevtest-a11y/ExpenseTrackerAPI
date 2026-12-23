using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Domain.Models;
using ExpenseTrackerAPI.Infrastructure.Data;
using ExpenseTrackerAPI.Service.Common;
using ExpenseTrackerAPI.Service.Expenses;
using ExpenseTrackerAPI.Utilities;
using Microsoft.EntityFrameworkCore;

namespace ExpenseTrackerAPI.Service.Receipts;

public interface IReceiptService
{
    // The file is null when the request had none. Its length is checked before it is read.
    Task<ServiceResult<ReceiptResponse>> SaveAsync(Guid expenseId, Stream? file, long length);
    Task<ServiceResult<FileContent>> GetAsync(Guid expenseId);
    Task<ServiceResult<bool>> DeleteAsync(Guid expenseId);
}

public sealed class ReceiptService : IReceiptService
{
    public const long MaxUploadBytes = 10 * 1024 * 1024;
    public const string UnsupportedPhoto = "Upload a JPEG, PNG or WebP photo.";

    private const string NoReceipt = "This expense has no receipt.";

    private readonly ExpenseDbContext _db;
    private readonly TimeProvider _clock;

    public ReceiptService(ExpenseDbContext db, TimeProvider clock)
    {
        _db = db;
        _clock = clock;
    }

    public async Task<ServiceResult<ReceiptResponse>> SaveAsync(Guid expenseId, Stream? file, long length)
    {
        if (!await _db.Expenses.AnyAsync(e => e.Id == expenseId))
            return ServiceResult<ReceiptResponse>.NotFound(ExpenseService.NotFoundMessage);
        if (file == null || length == 0)
            return ServiceResult<ReceiptResponse>.Invalid("Attach a photo in the 'file' field.");
        if (length > MaxUploadBytes)
            return ServiceResult<ReceiptResponse>.TooLarge("The photo can be up to 10 MB.");

        using var upload = new MemoryStream((int)length);
        await file.CopyToAsync(upload);

        var problem = ReceiptImage.Process(upload.ToArray(), out var image);
        if (problem == ImageProblem.TooManyPixels)
            return ServiceResult<ReceiptResponse>.TooLarge("The photo has too many pixels. Upload a smaller one.");
        if (problem != ImageProblem.None)
            return ServiceResult<ReceiptResponse>.Unsupported(UnsupportedPhoto);

        var receipt = await _db.Receipts.FirstOrDefaultAsync(r => r.ExpenseId == expenseId);
        if (receipt == null)
        {
            receipt = new Receipt { ExpenseId = expenseId };
            _db.Receipts.Add(receipt);
        }

        receipt.Data = image!.Data;
        receipt.ContentType = ReceiptImage.ContentType;
        receipt.SizeBytes = image.Data.Length;
        receipt.Width = image.Width;
        receipt.Height = image.Height;
        receipt.UploadedAt = _clock.GetUtcNow().UtcDateTime;

        try
        {
            await _db.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex))
        {
            return ServiceResult<ReceiptResponse>.Conflict("Another receipt was uploaded at the same time. Try again.");
        }
        catch (DbUpdateException ex) when (DbErrors.IsForeignKeyViolation(ex))
        {
            // The expense was deleted during the upload.
            return ServiceResult<ReceiptResponse>.NotFound(ExpenseService.NotFoundMessage);
        }

        return ServiceResult<ReceiptResponse>.Ok(new ReceiptResponse
        {
            SizeBytes = receipt.SizeBytes,
            Width = receipt.Width,
            Height = receipt.Height,
            UploadedAt = receipt.UploadedAt
        }, "Receipt saved.");
    }

    public async Task<ServiceResult<FileContent>> GetAsync(Guid expenseId)
    {
        var receipt = await _db.Receipts.AsNoTracking().FirstOrDefaultAsync(r => r.ExpenseId == expenseId);
        return receipt == null
            ? ServiceResult<FileContent>.NotFound(NoReceipt)
            : ServiceResult<FileContent>.Ok(new FileContent(receipt.Data, receipt.ContentType, $"receipt-{expenseId}.jpg"));
    }

    public async Task<ServiceResult<bool>> DeleteAsync(Guid expenseId) =>
        await _db.Receipts.Where(r => r.ExpenseId == expenseId).ExecuteDeleteAsync() == 0
            ? ServiceResult<bool>.NotFound(NoReceipt)
            : ServiceResult<bool>.Ok(true, "Receipt deleted.");
}
