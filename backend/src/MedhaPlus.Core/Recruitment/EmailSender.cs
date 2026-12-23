using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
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

public enum EmailOutcome { Accepted, InvalidAddress, TemporaryFailure, PermanentFailure }

public record EmailResult(EmailOutcome Outcome, string? MessageId, string? Error);

public interface IEmailSender
{
    Task<EmailResult> SendAsync(EmailMessage message, CancellationToken ct);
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
        var mime = Build(message);
        using var smtp = new SmtpClient { Timeout = 30_000 };
        var accepted = false;
        try
        {
            var security = _opt.AllowUnencrypted ? SecureSocketOptions.StartTlsWhenAvailable
                : _opt.Port == 465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls;
            await smtp.ConnectAsync(_opt.Host!, _opt.Port, security, ct);
            if (!string.IsNullOrEmpty(_opt.Username)) await smtp.AuthenticateAsync(_opt.Username, _opt.Password ?? "", ct);
            await smtp.SendAsync(mime, ct);
            accepted = true;
            await smtp.DisconnectAsync(true, ct);
            return new EmailResult(EmailOutcome.Accepted, mime.MessageId, null);
        }
        catch (Exception) when (accepted)
        {
            // The server already took the message; a failed goodbye must not cause a second copy.
            return new EmailResult(EmailOutcome.Accepted, mime.MessageId, null);
        }
        catch (SmtpCommandException ex)
        {
            var code = (int)ex.StatusCode;
            var error = $"{code} {ex.Message}";
            if (code is >= 400 and < 500) return new EmailResult(EmailOutcome.TemporaryFailure, null, error);
            return new EmailResult(ex.ErrorCode == SmtpErrorCode.RecipientNotAccepted && IsUnknownAddress(code, ex.Message)
                ? EmailOutcome.InvalidAddress : EmailOutcome.PermanentFailure, null, error);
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

    private MimeMessage Build(EmailMessage m)
    {
        var mime = new MimeMessage();
        mime.From.Add(new MailboxAddress(_opt.FromName, _opt.FromAddress!));
        mime.To.Add(new MailboxAddress(m.ToName, m.To));
        if (!string.IsNullOrWhiteSpace(_opt.ReplyTo)) mime.ReplyTo.Add(MailboxAddress.Parse(_opt.ReplyTo));
        mime.Subject = m.Subject;
        mime.MessageId = $"{Guid.NewGuid():N}@{_opt.FromAddress!.Split('@')[^1]}";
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
