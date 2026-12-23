namespace ExpenseTrackerAPI.Service.Common;

// A file the API returns as it is, not inside the usual response shape.
public sealed record FileContent(byte[] Data, string ContentType, string FileName);
