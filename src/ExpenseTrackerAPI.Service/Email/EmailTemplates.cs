using System.Net;
using System.Text;
using ExpenseTrackerAPI.Service.Account;

namespace ExpenseTrackerAPI.Service.Email;

// Every email the app sends. One layout makes both the HTML and the plain text, so they always say
// the same. Tables and inline styles only, and no pictures: that is what mail apps show reliably.
public static class EmailTemplates
{
    public const string VerifyEmailSubject = "Your Expense Tracker verification code";
    public const string WelcomeSubject = "Welcome to Expense Tracker";
    public const string ResetCodeSubject = "Your Expense Tracker reset code";
    public const string EveningReminderSubject = "Have you logged today's expenses?";
    public const string PasswordChangedSubject = "Your Expense Tracker password was changed";
    public const string AccountDeletedSubject = "Your Expense Tracker account was deleted";

    public static EmailMessage VerifyEmail(string to, string fullName, string code, TimeSpan lifetime) => Create(to, VerifyEmailSubject, new Content(
        $"One step left. The code expires in {lifetime.TotalMinutes:0} minutes.",
        "Verify your email",
        [$"Hi {FirstName(fullName) ?? "there"}, thank you for signing up. Type this code into the app to open your account."])
    {
        Code = code,
        Note = $"It expires in {lifetime.TotalMinutes:0} minutes and works once. Never share it: we will never ask you for it.",
        Closing = "If you didn't sign up, you can ignore this email. The account can't be used without this code."
    });

    public static EmailMessage Welcome(string to, string fullName) => Create(to, WelcomeSubject, new Content(
        "Your account is ready. Here is how to start.",
        FirstName(fullName) is { } name ? $"Welcome, {name}!" : "Welcome!",
        ["Your account is ready. Log what you spend, day by day, and see where your money goes."])
    {
        Steps =
        [
            ("Add your first expense", "Tap Add on the Today screen. An amount and a category are enough."),
            ("Set a budget", "Give the month or each day a limit, and the app warns you before you pass it."),
            ("Look at your reports", "See what each category costs you, and how this month compares with the last.")
        ],
        Closing = "You can export what you log, or delete your account, at any time."
    });

    public static EmailMessage ResetCode(string to, string fullName, string code, TimeSpan lifetime) => Create(to, ResetCodeSubject, new Content(
        $"The code expires in {lifetime.TotalMinutes:0} minutes.",
        "Reset your password",
        [$"Hi {FirstName(fullName) ?? "there"}, type this code into the app to choose a new password."])
    {
        Code = code,
        Note = $"It expires in {lifetime.TotalMinutes:0} minutes and works once. Never share it: we will never ask you for it.",
        Closing = "If you didn't ask for this, you can ignore this email. Your password stays the same."
    });

    public static EmailMessage EveningReminder(string to, string fullName, int logged) => Create(to, EveningReminderSubject, new Content(
        "Add it now, while you still remember.",
        "Log today's expenses",
        logged == 0
            ? [$"Hi {FirstName(fullName) ?? "there"}, nothing is logged for today yet. Open the app and add what you spent, while you still remember it.",
                "Tip: “Log my day” on the Today screen adds several expenses at once. Spent nothing? Then there is nothing to do."]
            : [$"Hi {FirstName(fullName) ?? "there"}, you have logged {(logged == 1 ? "1 expense" : $"{logged} expenses")} today. Well done!",
                "Is anything missing? Bus fares, airtime and snacks are easy to forget. Open the app and add them while you still remember."])
    {
        Closing = "You get this every evening around 8 pm. To stop it, open More in the app and turn off “Evening reminder”."
    });

    public static EmailMessage PasswordChanged(string to, string fullName) => Create(to, PasswordChangedSubject, new Content(
        "You have been logged out on every device.",
        "Your password was changed",
        [$"Hi {FirstName(fullName) ?? "there"}, the password of your Expense Tracker account has just been changed.",
            "You have been logged out on every device. Log in again with the new password."])
    {
        Closing = "If this wasn't you, open the app and use “Forgot password?” right away to set a new one."
    });

    public static EmailMessage AccountDeleted(string to, string fullName) => Create(to, AccountDeletedSubject, new Content(
        "Your account is closed.",
        "Your account was deleted",
        [$"Hi {FirstName(fullName) ?? "there"}, your Expense Tracker account has been deleted. You have been logged out on every device, and its expenses, budgets, income and receipt photos can no longer be opened.",
            $"We erase all of it for good after {AccountEraser.KeptDays} days.",
            "Thank you for using Expense Tracker. You are welcome to sign up again at any time, with a fresh start."])
    {
        Closing = "This is the last email you will get from us about this account."
    });

    private sealed record Content(string Preview, string Heading, string[] Paragraphs)
    {
        public string? Code { get; init; }
        public string? Note { get; init; }
        public (string Title, string Text)[] Steps { get; init; } = [];
        public required string Closing { get; init; }
    }

    // Anyone can sign up with someone else's email address, so a name that isn't plainly a name
    // (a link or an advert, say) is not repeated in the email.
    private static string? FirstName(string fullName)
    {
        var first = fullName.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
        return first.Length is > 0 and <= 30 && first.All(c => char.IsLetter(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.NonSpacingMark || c is '-' or '\'' or '’')
            ? first
            : null;
    }

    private static EmailMessage Create(string to, string subject, Content content) => new(to, subject, Text(content), Html(subject, content));

    private static string Text(Content content)
    {
        var parts = new List<string> { content.Heading };
        parts.AddRange(content.Paragraphs);
        if (content.Code != null)
            parts.Add(content.Code);
        if (content.Note != null)
            parts.Add(content.Note);
        parts.AddRange(content.Steps.Select((s, i) => $"{i + 1}. {s.Title}\n{s.Text}"));
        parts.Add(content.Closing);
        parts.Add("Expense Tracker");
        return string.Join("\n\n", parts);
    }

    private static string Html(string subject, Content content)
    {
        const string font = "font-family:'Segoe UI',Roboto,Helvetica,Arial,sans-serif;";
        var body = new StringBuilder();

        foreach (var paragraph in content.Paragraphs)
            body.Append($"""<p style="margin:0 0 16px;{font}font-size:16px;line-height:25px;color:#1B1F1D;">{Encode(paragraph)}</p>""");

        if (content.Code != null)
            body.Append($"""
                <table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" style="margin:8px 0 16px;"><tr>
                <td align="center" bgcolor="#E3EDE9" style="padding:22px 12px;border-radius:14px;{font}font-size:36px;line-height:42px;font-weight:700;letter-spacing:8px;color:#0A4335;">{Encode(content.Code)}</td>
                </tr></table>
                """);

        if (content.Note != null)
            body.Append($"""<p style="margin:0 0 16px;{font}font-size:14px;line-height:22px;color:#5C635F;">{Encode(content.Note)}</p>""");

        if (content.Steps.Length > 0)
        {
            body.Append("""<table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" style="margin:8px 0;">""");
            for (var i = 0; i < content.Steps.Length; i++)
                body.Append($"""
                    <tr>
                    <td width="32" valign="top" style="padding:0 14px 18px 0;"><table role="presentation" cellpadding="0" cellspacing="0" border="0"><tr><td width="32" height="32" align="center" bgcolor="#E3EDE9" style="border-radius:16px;{font}font-size:14px;line-height:32px;font-weight:700;color:#0E5A47;">{i + 1}</td></tr></table></td>
                    <td valign="top" style="padding:0 0 18px;{font}font-size:15px;line-height:22px;color:#5C635F;"><strong style="color:#1B1F1D;">{Encode(content.Steps[i].Title)}</strong><br>{Encode(content.Steps[i].Text)}</td>
                    </tr>
                    """);
            body.Append("</table>");
        }

        return $"""
            <!DOCTYPE html>
            <html lang="en">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <meta name="color-scheme" content="light">
            <title>{Encode(subject)}</title>
            </head>
            <body style="margin:0;padding:0;background-color:#F5F3EE;">
            <div style="display:none;max-height:0;overflow:hidden;font-size:1px;line-height:1px;color:#F5F3EE;">{Encode(content.Preview)}</div>
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" bgcolor="#F5F3EE">
            <tr><td align="center" style="padding:32px 16px;">
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" style="max-width:560px;">
            <tr><td bgcolor="#0E5A47" style="padding:22px 32px;border-radius:20px 20px 0 0;{font}font-size:18px;line-height:24px;font-weight:700;color:#FFFFFF;">Expense Tracker</td></tr>
            <tr><td bgcolor="#FFFFFF" align="left" style="padding:32px 32px 16px;">
            <h1 style="margin:0 0 16px;{font}font-size:26px;line-height:33px;font-weight:700;color:#1B1F1D;">{Encode(content.Heading)}</h1>
            {body}
            </td></tr>
            <tr><td bgcolor="#FFFFFF" align="left" style="padding:0 32px 28px;border-radius:0 0 20px 20px;">
            <p style="margin:0;padding:18px 0 0;border-top:1px solid #E3DFD6;{font}font-size:14px;line-height:21px;color:#5C635F;">{Encode(content.Closing)}</p>
            </td></tr>
            <tr><td align="center" style="padding:20px 24px 0;{font}font-size:12px;line-height:18px;color:#5C635F;">You got this email because this address was used for an Expense Tracker account.</td></tr>
            </table>
            </td></tr>
            </table>
            </body>
            </html>
            """;
    }

    private static string Encode(string text) => WebUtility.HtmlEncode(text);
}
