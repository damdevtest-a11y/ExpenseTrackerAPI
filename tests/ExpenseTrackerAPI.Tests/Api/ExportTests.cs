using System.Net;
using System.Text;
using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Service.Export;
using ExpenseTrackerAPI.Tests.Support;
using PdfSharp.Pdf.IO;

namespace ExpenseTrackerAPI.Tests.Api;

public sealed class ExportTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const string March = "from=2026-03-01&to=2026-03-31";

    private static async Task<(byte[] Data, string Type, string Name)> DownloadAsync(ApiClient user, string query)
    {
        using var response = await user.GetFileAsync("expenses/export?" + query);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadAsByteArrayAsync(), response.Content.Headers.ContentType!.MediaType!, response.Content.Headers.ContentDisposition!.FileName!);
    }

    [Fact]
    public async Task Csv_has_the_filtered_rows_oldest_first()
    {
        var user = await ApiClient.RegisterAsync(factory);
        await user.SpendAsync(1500.5m, "Food", new DateOnly(2026, 3, 9), "Suya, \"large\"", PaymentMethod.Card, "₦ café");
        await user.SpendAsync(800, "Transport", new DateOnly(2026, 3, 2), "=HYPERLINK(\"x\")");
        await user.SpendAsync(5, "Food", new DateOnly(2026, 4, 1), "April");

        var (data, type, name) = await DownloadAsync(user, March + "&format=CSV");

        Assert.Equal(("text/csv", "expenses-2026-03-01-to-2026-03-31.csv"), (type, name));
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, data[..3]);
        Assert.Equal(
            "Date,Description,Category,Payment method,Amount,Notes\r\n" +
            "2026-03-02,\"'=HYPERLINK(\"\"x\"\")\",Transport,Cash,800.00,\r\n" +
            "2026-03-09,\"Suya, \"\"large\"\"\",Food,Card,1500.50,₦ café\r\n",
            Encoding.UTF8.GetString(data[3..]));

        var food = await user.CategoryAsync("Food");
        Assert.DoesNotContain("Transport", Encoding.UTF8.GetString((await DownloadAsync(user, $"{March}&format=csv&categoryId={food.Id}")).Data));
    }

    [Theory]
    [InlineData("=1+1", "'=1+1")]
    [InlineData("+234", "'+234")]
    [InlineData("-5", "'-5")]
    [InlineData("@SUM(A1)", "'@SUM(A1)")]
    [InlineData("\tx", "'\tx")]
    [InlineData("\rx", "\"'\rx\"")]
    [InlineData("a=b", "a=b")]
    [InlineData(null, "")]
    public void Csv_cells_cannot_act_as_formulas(string? value, string expected) => Assert.Equal(expected, ExportService.CsvText(value));

    [Fact]
    public async Task Pdf_opens_with_awkward_text_and_income()
    {
        var user = await ApiClient.RegisterAsync(factory);
        await user.PostAsync<IncomeResponse>("income", new IncomeRequest { Amount = 9000, Date = new DateOnly(2026, 3, 1), Source = "Salary" });
        for (var i = 0; i < 60; i++)
            await user.SpendAsync(100 + i, i % 3 == 0 ? "Transport" : "Food", new DateOnly(2026, 3, 1 + i % 28),
                i switch { 0 => new string('W', 200), 1 => "Àmàlà ₦ 🍲 日本", 2 => null, _ => $"Item {i}" }, i % 2 == 0 ? PaymentMethod.BankTransfer : null);

        var (data, type, name) = await DownloadAsync(user, March + "&format=pdf");

        Assert.Equal(("application/pdf", "expenses-2026-03-01-to-2026-03-31.pdf"), (type, name));
        using var pdf = PdfReader.Open(new MemoryStream(data), PdfDocumentOpenMode.Import);
        Assert.InRange(pdf.PageCount, 2, 4);
    }

    [Fact]
    public async Task Empty_exports_are_a_header_row_or_a_note()
    {
        var user = await ApiClient.RegisterAsync(factory);
        Assert.Equal("Date,Description,Category,Payment method,Amount,Notes\r\n", Encoding.UTF8.GetString((await DownloadAsync(user, "format=csv")).Data[3..]));
        using var pdf = PdfReader.Open(new MemoryStream((await DownloadAsync(user, "format=pdf")).Data), PdfDocumentOpenMode.Import);
        Assert.Equal(1, pdf.PageCount);
    }

    [Fact]
    public async Task Exports_stop_at_10_000_rows()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var food = await user.CategoryAsync("Food");
        await factory.SqlAsync($"""
            INSERT INTO Expenses (Id, Amount, Date, CategoryId, Description, PaymentMethod, WorkspaceId, CreatedAt)
            SELECT TOP 10000 NEWID(), 1, '2026-03-05', {food.Id}, 'Bulk', 'Cash', {user.WorkspaceId}, SYSUTCDATETIME()
            FROM sys.all_columns a CROSS JOIN sys.all_columns b
            """);
        Assert.Equal(10_002, Encoding.UTF8.GetString((await DownloadAsync(user, March + "&format=csv")).Data).Split("\r\n").Length);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        await DownloadAsync(user, March + "&format=pdf");
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"The largest PDF took {watch.Elapsed.TotalSeconds:0.0} s");

        await user.SpendAsync(1, date: new DateOnly(2026, 3, 6));
        Assert.Contains("Narrow the date range", (await user.GetAsync<object>($"expenses/export?{March}&format=csv")).Expect(HttpStatusCode.BadRequest).Body.Message);
    }

    [Theory]
    [InlineData("format=xlsx")]
    [InlineData("")]
    [InlineData("format=csv&from=2026-03-31&to=2026-03-01")]
    public async Task Bad_requests_are_refused(string query)
    {
        var user = await ApiClient.RegisterAsync(factory);
        (await user.GetAsync<object>("expenses/export?" + query)).Expect(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task An_export_never_contains_another_workspace()
    {
        var alice = await ApiClient.RegisterAsync(factory);
        var bob = await ApiClient.RegisterAsync(factory);
        await alice.SpendAsync(1, description: "Alice only");
        await bob.SpendAsync(1, description: "Bob only");
        var csv = Encoding.UTF8.GetString((await DownloadAsync(bob, "format=csv")).Data);
        Assert.Contains("Bob only", csv);
        Assert.DoesNotContain("Alice", csv);
    }
}
