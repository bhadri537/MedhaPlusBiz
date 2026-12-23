using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MedhaPlus.Core.Domain;
using Microsoft.Extensions.Options;
using MimeKit;

namespace MedhaPlus.Core.Recruitment;

public class EmailOptions
{
    public const string Section = "Email";
    public string? Host { get; set; }
    public int Port { get; set; } = 587;
    public string? Username { get; set; }
    public string? Password { get; set; }
    public string? FromAddress { get; set; }
    public string FromName { get; set; } = "MedhaPlus";
    public string? ReplyTo { get; set; }
    /// <summary>Only for a test server on your own machine. Otherwise the connection must be encrypted.</summary>
    public bool AllowUnencrypted { get; set; }
    public int MaxPerMinute { get; set; } = 20;
    /// <summary>Secret for the bounce webhook, POST /api/recruitment/email-events. The webhook is off while it is empty.</summary>
    public string? EventsToken { get; set; }
    public bool IsConfigured => !string.IsNullOrWhiteSpace(Host) && !string.IsNullOrWhiteSpace(FromAddress);
}

public record EmailMessage(string To, string ToName, string Subject, string Text, string UnsubscribeUrl);

public record EmailRecipient(string Address, string Name, MailField Field);

/// <summary>One email for several people. UnsubscribeUrl belongs to one person, so it is only set when there is a single recipient.</summary>
public record SharedEmail(IReadOnlyList<EmailRecipient> Recipients, string Subject, string Text, string? UnsubscribeUrl, string? AttachmentPath,
    string? Html = null, IReadOnlyList<InlineImage>? Images = null);

/// <summary>A picture that is part of the email. The HTML shows it with src="cid:ContentId".</summary>
public record InlineImage(string ContentId, string Path);

/// <summary>Refused holds the addresses that the email service rejected while it accepted the email for the others.</summary>
public record SharedEmailResult(EmailResult Result, IReadOnlyDictionary<string, EmailResult> Refused);

public enum EmailOutcome { Accepted, InvalidAddress, TemporaryFailure, PermanentFailure }

public record EmailResult(EmailOutcome Outcome, string? MessageId, string? Error);

public interface IEmailSender
{
    Task<EmailResult> SendAsync(EmailMessage message, CancellationToken ct);
    Task<SharedEmailResult> SendSharedAsync(SharedEmail message, CancellationToken ct);
}

/// <summary>Sends through any SMTP service (Hostinger, Gmail, Zoho, Brevo, Amazon SES...).</summary>
public partial class SmtpEmailSender(IOptions<EmailOptions> options) : IEmailSender
{
    private readonly EmailOptions _opt = options.Value;

    [GeneratedRegex(@"\b5\.(\d{1,3})\.\d{1,3}\b")]
    private static partial Regex EnhancedCodeRegex();

    [GeneratedRegex(@"https?://[^\s<>""]+")]
    private static partial Regex UrlRegex();

    public async Task<EmailResult> SendAsync(EmailMessage message, CancellationToken ct)
    {
        if (!_opt.IsConfigured) return new EmailResult(EmailOutcome.PermanentFailure, null, "Email is not set up on the server.");
        using var smtp = new SmtpClient { Timeout = 30_000 };
        return await DeliverAsync(smtp, new SmtpSendRequest(Build(message)), ct);
    }

    public async Task<SharedEmailResult> SendSharedAsync(SharedEmail message, CancellationToken ct)
    {
        if (!_opt.IsConfigured) return new SharedEmailResult(new EmailResult(EmailOutcome.PermanentFailure, null, "Email is not set up on the server."), new Dictionary<string, EmailResult>());
        using var smtp = new SmtpClient { Timeout = message.AttachmentPath is null && message.Images is not { Count: > 0 } ? 30_000 : 120_000 };
        using var mime = BuildShared(message);
        // The recipients are passed separately, so hidden (Bcc) addresses never appear in the email itself.
        var request = new TolerantSendRequest(mime, mime.From.Mailboxes.First(), message.Recipients.Select(r => new MailboxAddress(r.Name, r.Address)));
        var result = await DeliverAsync(smtp, request, ct);
        return new SharedEmailResult(result, request.Refused);
    }

    /// <summary>Remembers refused addresses and carries on, so that one wrong address does not stop the email for everyone.</summary>
    private sealed class TolerantSendRequest(MimeMessage message, MailboxAddress sender, IEnumerable<MailboxAddress> recipients) : SmtpSendRequest(message, sender, recipients)
    {
        public Dictionary<string, EmailResult> Refused { get; } = new(StringComparer.OrdinalIgnoreCase);

        public override void OnRecipientNotAccepted(MailboxAddress recipient, SmtpResponse response) =>
            Refused[recipient.Address] = Refusal((int)response.StatusCode, response.ResponseText, true);
    }

    private static EmailResult Refusal(int code, string text, bool aboutRecipient) => new(
        code is >= 400 and < 500 ? EmailOutcome.TemporaryFailure
        : aboutRecipient && IsUnknownAddress(code, text) ? EmailOutcome.InvalidAddress : EmailOutcome.PermanentFailure, null, $"{code} {text}");

    private async Task<EmailResult> DeliverAsync(SmtpClient smtp, SmtpSendRequest request, CancellationToken ct)
    {
        var accepted = false;
        try
        {
            var security = _opt.AllowUnencrypted ? SecureSocketOptions.StartTlsWhenAvailable
                : _opt.Port == 465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls;
            await smtp.ConnectAsync(_opt.Host!, _opt.Port, security, ct);
            if (!string.IsNullOrEmpty(_opt.Username)) await smtp.AuthenticateAsync(_opt.Username, _opt.Password ?? "", ct);
            await smtp.SendAsync(request, ct);
            accepted = true;
            await smtp.DisconnectAsync(true, ct);
            return new EmailResult(EmailOutcome.Accepted, request.Message.MessageId, null);
        }
        catch (Exception) when (accepted)
        {
            // The server already took the message; a failed goodbye must not cause a second copy.
            return new EmailResult(EmailOutcome.Accepted, request.Message.MessageId, null);
        }
        catch (SmtpCommandException ex)
        {
            return Refusal((int)ex.StatusCode, ex.Message, ex.ErrorCode == SmtpErrorCode.RecipientNotAccepted);
        }
        catch (AuthenticationException ex)
        {
            return new EmailResult(EmailOutcome.PermanentFailure, null, "The email service rejected the sign-in: " + ex.Message);
        }
        catch (NotSupportedException ex)
        {
            return new EmailResult(EmailOutcome.PermanentFailure, null, "The email service does not offer an encrypted connection: " + ex.Message);
        }
        catch (Exception ex) when (ex is SocketException or IOException or TimeoutException or ServiceNotConnectedException or SmtpProtocolException or SslHandshakeException)
        {
            return new EmailResult(EmailOutcome.TemporaryFailure, null, "Could not reach the email service: " + ex.Message);
        }
    }

    /// <summary>
    /// 5.1.x means the address is wrong. Other rejections (5.7.x policy, 5.2.x mailbox full or disabled) say nothing
    /// about the address, so the contact must not be marked invalid for them.
    /// </summary>
    internal static bool IsUnknownAddress(int code, string text) =>
        EnhancedCodeRegex().Match(text) is { Success: true } m ? m.Groups[1].Value == "1" : code is 550 or 551 or 553;

    private MimeMessage NewMime(string subject)
    {
        var mime = new MimeMessage();
        mime.From.Add(new MailboxAddress(_opt.FromName, _opt.FromAddress!));
        if (!string.IsNullOrWhiteSpace(_opt.ReplyTo)) mime.ReplyTo.Add(MailboxAddress.Parse(_opt.ReplyTo));
        mime.Subject = subject;
        mime.MessageId = $"{Guid.NewGuid():N}@{_opt.FromAddress!.Split('@')[^1]}";
        return mime;
    }

    private MimeMessage BuildShared(SharedEmail m)
    {
        var mime = NewMime(m.Subject);
        foreach (var r in m.Recipients.Where(r => r.Field != MailField.Bcc))
            (r.Field == MailField.To ? mime.To : mime.Cc).Add(new MailboxAddress(r.Name, r.Address));
        // The usual way to address an email when everyone is hidden.
        if (mime.To.Count == 0 && mime.Cc.Count == 0) mime.To.Add(new GroupAddress("undisclosed-recipients"));

        // A shared email cannot hold a personal link: anyone could use it to unsubscribe somebody else.
        var replyTo = mime.ReplyTo.Mailboxes.FirstOrDefault()?.Address ?? _opt.FromAddress!;
        mime.Headers.Add("List-Unsubscribe", m.UnsubscribeUrl is null ? $"<mailto:{replyTo}?subject=Unsubscribe>" : $"<{m.UnsubscribeUrl}>");
        if (m.UnsubscribeUrl is not null) mime.Headers.Add("List-Unsubscribe-Post", "List-Unsubscribe=One-Click");
        var footer = m.UnsubscribeUrl is null ? $"Don't want these emails? Write to {replyTo} with the subject \"Unsubscribe\"." : $"Don't want these emails? Unsubscribe: {m.UnsubscribeUrl}";
        var body = new BodyBuilder
        {
            TextBody = $"{m.Text}\n\n--\n{footer}\n",
            HtmlBody = $"""
                <div style="font-family:Arial,sans-serif;font-size:15px;line-height:1.5;color:#191919;max-width:600px">
                {m.Html ?? ToHtml(m.Text)}
                <p style="font-size:12px;color:#5c6166;margin-top:28px">{ToHtml(footer)}</p>
                </div>
                """,
        };
        foreach (var image in m.Images ?? [])
        {
            var part = body.LinkedResources.Add(Path.GetFileName(image.Path), File.ReadAllBytes(image.Path), ContentType.Parse(MimeTypes.GetMimeType(image.Path)));
            part.ContentId = image.ContentId;
        }
        if (m.AttachmentPath is not null)
            body.Attachments.Add("attachment" + Path.GetExtension(m.AttachmentPath), File.ReadAllBytes(m.AttachmentPath), ContentType.Parse(MimeTypes.GetMimeType(m.AttachmentPath)));
        mime.Body = body.ToMessageBody();
        return mime;
    }

    private MimeMessage Build(EmailMessage m)
    {
        var mime = NewMime(m.Subject);
        mime.To.Add(new MailboxAddress(m.ToName, m.To));
        mime.Headers.Add("List-Unsubscribe", $"<{m.UnsubscribeUrl}>");
        mime.Headers.Add("List-Unsubscribe-Post", "List-Unsubscribe=One-Click");
        mime.Body = new BodyBuilder
        {
            TextBody = $"{m.Text}\n\n--\nDon't want these emails? Unsubscribe: {m.UnsubscribeUrl}\n",
            HtmlBody = $"""
                <div style="font-family:Arial,sans-serif;font-size:15px;line-height:1.5;color:#191919;max-width:600px">
                {ToHtml(m.Text)}
                <p style="font-size:12px;color:#5c6166;margin-top:28px">Don't want these emails? <a href="{WebUtility.HtmlEncode(m.UnsubscribeUrl)}">Unsubscribe</a></p>
                </div>
                """,
        }.ToMessageBody();
        return mime;
    }

    private static string ToHtml(string text)
    {
        var html = new System.Text.StringBuilder();
        var pos = 0;
        foreach (Match m in UrlRegex().Matches(text))
        {
            var url = m.Value.TrimEnd('.', ',', ')', '!', '?', ';', ':');
            html.Append(WebUtility.HtmlEncode(text[pos..m.Index]));
            html.Append($"<a href=\"{WebUtility.HtmlEncode(url)}\">{WebUtility.HtmlEncode(url)}</a>");
            pos = m.Index + url.Length;
        }
        html.Append(WebUtility.HtmlEncode(text[pos..]));
        return html.ToString().ReplaceLineEndings("<br>\n");
    }
}
