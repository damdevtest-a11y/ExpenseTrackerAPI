namespace ExpenseTrackerAPI.Contracts;

// A stored receipt photo: always an upright JPEG, made smaller and without the original's metadata.
public sealed class ReceiptResponse
{
    public int SizeBytes { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public DateTime UploadedAt { get; set; }
}
