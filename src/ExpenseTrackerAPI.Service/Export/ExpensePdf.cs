using System.Globalization;
using System.Reflection;
using ExpenseTrackerAPI.Domain.Models;
using ExpenseTrackerAPI.Service.Common;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;
using PdfSharp.Fonts;

namespace ExpenseTrackerAPI.Service.Export;

// The PDF statement: who and when, totals, totals by category, then every expense.
public static class ExpensePdf
{
    private const int MaxTableRows = 500;

    private static readonly Color Accent = new(0x1f, 0x6f, 0x78);
    private static readonly Color HeaderFill = new(0xe6, 0xf0, 0xf1);
    private static readonly Color Rule = new(0xd5, 0xdd, 0xe0);
    private static readonly Color Muted = new(0x5b, 0x6b, 0x72);

    // PDFsharp takes one font resolver per process.
    private static readonly Lazy<bool> Fonts = new(() =>
    {
        GlobalFontSettings.FontResolver ??= new EmbeddedFonts();
        return true;
    });

    public static byte[] Render(Workspace workspace, DateRange range, List<Expense> expenses, decimal income, bool filtered)
    {
        _ = Fonts.Value;

        var document = new Document();
        document.Info.Title = $"{workspace.Name}: expenses";
        var normal = document.Styles[StyleNames.Normal]!;
        normal.Font.Name = "Open Sans";
        normal.Font.Size = 9;

        var section = document.AddSection();
        section.PageSetup.PageWidth = Unit.FromMillimeter(210);
        section.PageSetup.PageHeight = Unit.FromMillimeter(297);
        section.PageSetup.LeftMargin = section.PageSetup.RightMargin = Unit.FromCentimeter(1.8);
        section.PageSetup.TopMargin = Unit.FromCentimeter(1.6);
        section.PageSetup.BottomMargin = Unit.FromCentimeter(1.8);

        var footer = section.Footers.Primary.AddParagraph();
        footer.Format.Alignment = ParagraphAlignment.Center;
        footer.Format.Font.Size = 8;
        footer.Format.Font.Color = Muted;
        footer.AddText("Page ");
        footer.AddPageField();
        footer.AddText(" of ");
        footer.AddNumPagesField();

        var title = section.AddParagraph(Printable(workspace.Name));
        title.Format.Font.Size = 17;
        title.Format.Font.Bold = true;
        title.Format.Font.Color = Accent;
        var period = section.AddParagraph($"Expenses from {Day(range.From)} to {Day(range.To)}. Amounts in {workspace.Currency}.{(filtered ? " Some expenses are filtered out." : "")}");
        period.Format.Font.Color = Muted;
        period.Format.SpaceAfter = 12;

        if (expenses.Count == 0)
            section.AddParagraph("No expenses in this period.");

        var spent = expenses.Sum(e => e.Amount);
        if (expenses.Count > 0 || income > 0)
            AddTotals(section, spent, income);

        if (expenses.Count > 0)
        {
            AddCategories(section, expenses);
            AddExpenses(section, expenses);
        }

        var renderer = new PdfDocumentRenderer { Document = document };
        renderer.RenderDocument();
        using var output = new MemoryStream();
        renderer.PdfDocument.Save(output, false);
        return output.ToArray();
    }

    private static void AddTotals(Section section, decimal spent, decimal income)
    {
        var table = NewTable(section, 4, 4);
        void Row(string label, decimal amount, bool bold)
        {
            var row = table.AddRow();
            row.Cells[0].AddParagraph(label);
            Amount(row.Cells[1], amount);
            row.Format.Font.Bold = bold;
        }

        Row("Spent", spent, income == 0);
        if (income > 0)
        {
            Row("Income", income, false);
            Row("Net", income - spent, true);
        }
    }

    private static void AddCategories(Section section, List<Expense> expenses)
    {
        Heading(section, "By category");
        var table = NewTable(section, 8, 2.4, 4);
        Header(table, "Category", "Expenses", "Total");
        foreach (var group in expenses.GroupBy(e => e.CategoryId)
                     .Select(g => (g.First().Category!.Name, Count: g.Count(), Total: g.Sum(e => e.Amount)))
                     .OrderByDescending(g => g.Total).ThenBy(g => g.Name))
        {
            var row = table.AddRow();
            row.Cells[0].AddParagraph(Printable(group.Name));
            Right(row.Cells[1], group.Count.ToString("N0", CultureInfo.InvariantCulture));
            Amount(row.Cells[2], group.Total);
        }
    }

    // A table per month, and never a very long one: MigraDoc's time grows much faster than the
    // rows when a table with a repeated header gets long.
    private static void AddExpenses(Section section, List<Expense> expenses)
    {
        var months = expenses.GroupBy(e => (e.Date.Year, e.Date.Month)).ToList();
        foreach (var month in months)
        {
            var name = months.Count == 1 ? "Expenses" : month.First().Date.ToString("MMMM yyyy", CultureInfo.InvariantCulture);
            var continued = string.Empty;
            foreach (var rows in month.Chunk(MaxTableRows))
            {
                AddExpenseTable(section, name + continued, rows);
                continued = " (continued)";
            }
        }
    }

    private static void AddExpenseTable(Section section, string heading, Expense[] expenses)
    {
        Heading(section, heading);
        var table = NewTable(section, 2.4, 6.2, 3.4, 2.6, 2.8);
        Header(table, "Date", "Description", "Category", "Paid with", "Amount");
        foreach (var expense in expenses)
        {
            var row = table.AddRow();
            row.Cells[0].AddParagraph(Day(expense.Date));
            row.Cells[1].AddParagraph(Printable(expense.Description));
            row.Cells[2].AddParagraph(Printable(expense.Category!.Name));
            row.Cells[3].AddParagraph(Method(expense.PaymentMethod));
            Amount(row.Cells[4], expense.Amount);
        }
    }

    private static void Heading(Section section, string text)
    {
        var heading = section.AddParagraph(text);
        heading.Format.Font.Size = 11;
        heading.Format.Font.Bold = true;
        heading.Format.SpaceBefore = 14;
        heading.Format.SpaceAfter = 4;
        heading.Format.KeepWithNext = true;
    }

    private static Table NewTable(Section section, params double[] widthsCm)
    {
        var table = section.AddTable();
        table.Borders.Bottom.Width = 0.5;
        table.Borders.Bottom.Color = Rule;
        table.TopPadding = table.BottomPadding = 2;
        foreach (var width in widthsCm)
            table.AddColumn(Unit.FromCentimeter(width));
        return table;
    }

    // Repeated at the top of every page. Numbers are in the last columns, aligned right.
    private static void Header(Table table, params string[] titles)
    {
        var row = table.AddRow();
        row.HeadingFormat = true;
        row.Format.Font.Bold = true;
        row.Shading.Color = HeaderFill;
        for (var i = 0; i < titles.Length; i++)
        {
            if (titles[i] is "Expenses" or "Total" or "Amount")
                Right(row.Cells[i], titles[i]);
            else
                row.Cells[i].AddParagraph(titles[i]);
        }
    }

    private static void Amount(Cell cell, decimal amount) => Right(cell, amount.ToString("N2", CultureInfo.InvariantCulture));

    private static void Right(Cell cell, string text) => cell.AddParagraph(text).Format.Alignment = ParagraphAlignment.Right;

    private static string Day(DateOnly date) => date.ToString("d MMM yyyy", CultureInfo.InvariantCulture);

    private static string Method(Contracts.PaymentMethod method) => method switch
    {
        Contracts.PaymentMethod.BankTransfer => "Bank transfer",
        Contracts.PaymentMethod.MobileMoney => "Mobile money",
        _ => method.ToString()
    };

    // On one line, with very long words split so they wrap instead of running into the next
    // column. Open Sans has no naira sign, so it is spelled out.
    private static string Printable(string? text)
    {
        const int longestWord = 18;
        var words = (text ?? string.Empty).Replace("₦", "NGN ").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .SelectMany(word => word.Length <= longestWord ? new[] { word } : word.Chunk(longestWord).Select(part => new string(part)));
        return string.Join(' ', words);
    }

    // Open Sans from this assembly, whatever fonts the server has.
    private sealed class EmbeddedFonts : IFontResolver
    {
        public FontResolverInfo? ResolveTypeface(string familyName, bool bold, bool italic) =>
            new(bold ? "OpenSans-Bold" : italic ? "OpenSans-Italic" : "OpenSans-Regular");

        public byte[]? GetFont(string faceName)
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"Fonts.{faceName}.ttf");
            if (stream == null)
                return null;

            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            return copy.ToArray();
        }
    }
}
