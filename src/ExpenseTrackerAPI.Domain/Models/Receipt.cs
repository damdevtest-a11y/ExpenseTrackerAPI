namespace ExpenseTrackerAPI.Domain.Models;

// The photo of one expense's receipt. In its own table, so listing expenses never loads it.
public class Receipt : TenantEntity
{
    public Guid ExpenseId { get; set; }
    public byte[] Data { get; set; } = Array.Empty<byte>();
    public string ContentType { get; set; } = string.Empty;
    public int SizeBytes { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public DateTime UploadedAt { get; set; }
}
