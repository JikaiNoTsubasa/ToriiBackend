using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Ganss.Xss;
using MimeKit;
using MimeKit.Cryptography;

namespace Torii.Api.Services.InboundMail;

/// <summary>
/// Reading emails for tickets: automatic message detection, sender authentication, ticket
/// references, and conversion of the body to safe HTML for a <c>TicketMessage</c>.
/// </summary>
public static partial class MailContent
{
    /// <summary>Same limits as the ticket endpoints (see CreateTicketRequest).</summary>
    public const int MaxTitleLength = 200;
    public const int MaxContentLength = 50_000;
    private const int MaxTextLength = 40_000;

    /// <summary>
    /// Email HTML reduced to plain formatting: no styles / classes (they would leak into the
    /// app's layout), no images (remote ones track the reader, inline ones are not served).
    /// </summary>
    private static readonly HtmlSanitizer Sanitizer = CreateSanitizer();

    private static HtmlSanitizer CreateSanitizer()
    {
        var sanitizer = new HtmlSanitizer();
        sanitizer.AllowedAttributes.Remove("style");
        sanitizer.AllowedAttributes.Remove("class");
        sanitizer.AllowedAttributes.Remove("id");
        sanitizer.AllowedTags.Remove("img");
        sanitizer.AllowedSchemes.Add("mailto");
        return sanitizer;
    }

    // ---------------------------------------------------------------- automatic messages

    /// <summary>
    /// Why the email is an automatic one (out-of-office, bounce, mailing list…) that must not
    /// become a ticket, or null for a human email.
    /// </summary>
    public static string? AutomaticReason(MimeMessage message)
    {
        var headers = message.Headers;
        var autoSubmitted = headers["Auto-Submitted"];
        if (!string.IsNullOrWhiteSpace(autoSubmitted) && !autoSubmitted.Trim().Equals("no", StringComparison.OrdinalIgnoreCase))
            return $"Automatic message (Auto-Submitted: {autoSubmitted.Trim()}).";
        if (headers.Contains("X-Autoreply") || headers.Contains("X-Autorespond"))
            return "Automatic reply.";

        var precedence = headers["Precedence"]?.Trim().ToLowerInvariant();
        if (precedence is "bulk" or "junk" or "list" or "auto_reply")
            return $"Bulk message (Precedence: {precedence}).";
        if (headers.Contains(HeaderId.ListId))
            return "Mailing list message.";

        if (message.Body is MultipartReport)
            return "Delivery report (bounce).";
        if (headers[HeaderId.ReturnPath]?.Trim() == "<>")
            return "Message with an empty Return-Path (bounce).";

        var local = Sender(message)?.LocalPart.ToLowerInvariant();
        if (local is "mailer-daemon" or "postmaster" or "noreply" or "no-reply" or "donotreply" or "do-not-reply")
            return $"Sent by a robot address ({Sender(message)!.Address}).";

        return null;
    }

    /// <summary>The From mailbox (first one), or null when the header is missing.</summary>
    public static MailboxAddress? Sender(MimeMessage message) => message.From.Mailboxes.FirstOrDefault();

    // ---------------------------------------------------------------- sender authentication

    /// <summary>
    /// Whether the receiving server authenticated the From domain: DMARC pass, or DKIM / SPF pass
    /// for the same (or a parent / child) domain. Only the topmost <c>Authentication-Results</c>
    /// header is trusted: it is the one added by our own server, the lower ones can be forged.
    /// </summary>
    public static bool IsSenderAuthenticated(MimeMessage message, out string details)
    {
        var fromDomain = Sender(message)?.Domain?.ToLowerInvariant();
        if (string.IsNullOrEmpty(fromDomain))
        {
            details = "No From address.";
            return false;
        }

        var header = message.Headers.FirstOrDefault(h => h.Id == HeaderId.AuthenticationResults);
        if (header is null || !AuthenticationResults.TryParse(header.RawValue, out var results))
        {
            details = "No Authentication-Results header from the mail server.";
            return false;
        }

        foreach (var result in results.Results)
        {
            if (!result.Result.Equals("pass", StringComparison.OrdinalIgnoreCase))
                continue;

            switch (result.Method.ToLowerInvariant())
            {
                case "dmarc":
                    details = "DMARC pass.";
                    return true;
                case "dkim" when Aligned(Property(result, "header", "d") ?? DomainOf(Property(result, "header", "i")), fromDomain):
                    details = "DKIM pass.";
                    return true;
                case "spf" when Aligned(DomainOf(Property(result, "smtp", "mailfrom")), fromDomain):
                    details = "SPF pass.";
                    return true;
            }
        }

        details = $"Sender domain {fromDomain} not authenticated ({header.Value.Trim()}).";
        return false;
    }

    private static string? Property(AuthenticationMethodResult result, string type, string name)
        => result.Properties.FirstOrDefault(p =>
            p.PropertyType.Equals(type, StringComparison.OrdinalIgnoreCase) &&
            p.Property.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value;

    /// <summary>Domain of an address ("a@b.com" → "b.com"); a bare domain is returned as is.</summary>
    private static string? DomainOf(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var at = value.LastIndexOf('@');
        return at >= 0 ? value[(at + 1)..] : value;
    }

    /// <summary>Relaxed alignment: same domain, or one is a subdomain of the other.</summary>
    private static bool Aligned(string? domain, string fromDomain)
    {
        if (string.IsNullOrWhiteSpace(domain))
            return false;
        domain = domain.Trim().ToLowerInvariant();
        return domain == fromDomain || domain.EndsWith("." + fromDomain) || fromDomain.EndsWith("." + domain);
    }

    // ---------------------------------------------------------------- ticket references

    /// <summary>
    /// Ticket tagged in the subject: a tenant number ("Re: [T26000123] Printer down") or a global
    /// reference ("[TK26-7K4P-9QXM]", R28), uppercased; the caller tells them apart (TK prefix).
    /// </summary>
    public static string? TicketTag(string? subject)
    {
        var match = subject is null ? null : TicketTagRegex().Match(subject);
        return match is { Success: true } ? match.Groups[1].Value.ToUpperInvariant() : null;
    }

    /// <summary>Message-IDs this email answers (In-Reply-To first, then References, newest first).</summary>
    public static IReadOnlyList<string> ReferencedIds(MimeMessage message)
    {
        var ids = new List<string>();
        if (!string.IsNullOrEmpty(message.InReplyTo))
            ids.Add(message.InReplyTo);
        ids.AddRange(message.References.Reverse());
        return ids.Distinct().ToList();
    }

    /// <summary>Ticket title from the subject: reply / forward prefixes removed, cut to the limit.</summary>
    public static string Title(string? subject)
    {
        var title = ReplyPrefixRegex().Replace(subject ?? "", "").Trim();
        if (title.Length == 0)
            title = "(no subject)";
        return title.Length <= MaxTitleLength ? title : title[..(MaxTitleLength - 1)] + "…";
    }

    // ---------------------------------------------------------------- body

    /// <summary>
    /// Body of a new ticket: the sanitized HTML part, or the text part converted to HTML.
    /// Too long a body falls back to truncated text.
    /// </summary>
    public static string NewTicketHtml(MimeMessage message)
    {
        if (!string.IsNullOrWhiteSpace(message.HtmlBody))
        {
            var html = Sanitizer.Sanitize(message.HtmlBody).Trim();
            if (!IsBlankHtml(html) && html.Length <= MaxContentLength)
                return html;
        }
        return TextToHtml(BodyText(message));
    }

    /// <summary>
    /// Body of a reply: the text without the quoted previous messages (kept whole when nothing
    /// would remain), converted to HTML.
    /// </summary>
    public static string ReplyHtml(MimeMessage message)
    {
        var text = BodyText(message);
        var stripped = StripQuotes(text);
        return TextToHtml(string.IsNullOrWhiteSpace(stripped) ? text : stripped);
    }

    /// <summary>Text part, or text extracted from the HTML part.</summary>
    private static string BodyText(MimeMessage message)
        => !string.IsNullOrWhiteSpace(message.TextBody) ? message.TextBody : HtmlToText(message.HtmlBody ?? "");

    /// <summary>Paragraphs (blank-line separated) with line breaks, HTML-encoded, cut to the limit.</summary>
    public static string TextToHtml(string text)
    {
        text = text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if (text.Length > MaxTextLength)
            text = text[..MaxTextLength] + "\n\n[…] (truncated: the full email is kept in the administration)";
        if (text.Length == 0)
            return "<p><em>(empty email)</em></p>";

        var html = new StringBuilder();
        foreach (var paragraph in BlankLinesRegex().Split(text))
        {
            var lines = paragraph.Split('\n').Select(l => WebUtility.HtmlEncode(l.TrimEnd()));
            html.Append("<p>").Append(string.Join("<br>", lines)).Append("</p>");
        }
        return html.ToString();
    }

    /// <summary>
    /// Cuts the text at the first reply header ("On … wrote:", "-----Original Message-----",
    /// Outlook's "From: / Sent:" block…) and drops the "&gt;" quoted lines.
    /// </summary>
    public static string StripQuotes(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var kept = new List<string>();
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (QuoteHeaderRegex().IsMatch(line) || IsOutlookHeader(lines, i))
                break;
            if (!line.StartsWith('>'))
                kept.Add(lines[i]);
        }
        return string.Join('\n', kept).Trim();
    }

    /// <summary>"From: …" followed within a few lines by "Sent:" / "Date:" / "To:" (Outlook, Apple Mail).</summary>
    private static bool IsOutlookHeader(string[] lines, int index)
    {
        if (!FromLineRegex().IsMatch(lines[index].Trim()))
            return false;
        return lines.Skip(index + 1).Take(4).Any(l => HeaderLineRegex().IsMatch(l.Trim()));
    }

    private static string HtmlToText(string html)
    {
        var text = InvisibleElementRegex().Replace(html, "");
        text = BlockEndRegex().Replace(text, "\n");
        text = HtmlTagRegex().Replace(text, "");
        return WebUtility.HtmlDecode(text);
    }

    private static bool IsBlankHtml(string html)
        => string.IsNullOrWhiteSpace(WebUtility.HtmlDecode(HtmlTagRegex().Replace(html, " ")));

    [GeneratedRegex(@"\[(T\d{8,}|TK\d{2}-?[0-9A-Z]{4}-?[0-9A-Z]{4})\]", RegexOptions.IgnoreCase)]
    private static partial Regex TicketTagRegex();

    [GeneratedRegex(@"^(\s*(re|fw|fwd|tr|aw|wg|sv|antw)\s*(\[\d+\])?\s*:\s*)+", RegexOptions.IgnoreCase)]
    private static partial Regex ReplyPrefixRegex();

    [GeneratedRegex(@"\n\s*\n")]
    private static partial Regex BlankLinesRegex();

    [GeneratedRegex(@"^(-{2,}\s*(original message|message d'origine|ursprüngliche nachricht)\s*-{2,}|_{10,}|on .+ wrote:|le .+ a écrit\s*:|am .+ schrieb .+:)$",
        RegexOptions.IgnoreCase)]
    private static partial Regex QuoteHeaderRegex();

    [GeneratedRegex(@"^\*?(from|de|von)\s?:\*?\s", RegexOptions.IgnoreCase)]
    private static partial Regex FromLineRegex();

    [GeneratedRegex(@"^\*?(sent|date|to|envoyé|à|gesendet|an)\s?:\*?\s", RegexOptions.IgnoreCase)]
    private static partial Regex HeaderLineRegex();

    [GeneratedRegex(@"<(head|style|script)\b.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex InvisibleElementRegex();

    [GeneratedRegex(@"<\s*(br\s*/?|/p|/div|/li|/tr|/h[1-6]|/blockquote)\s*>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockEndRegex();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex HtmlTagRegex();
}
