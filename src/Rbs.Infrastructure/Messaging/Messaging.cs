using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;
using Rbs.Application.Abstractions;

namespace Rbs.Infrastructure.Messaging;

public sealed class SmtpOptions
{
    public const string Section = "Smtp";
    public string? Host { get; set; }
    public int Port { get; set; } = 587;
    public string? Username { get; set; }
    public string? Password { get; set; }
    public string From { get; set; } = "billing@example.com";
    public bool UseStartTls { get; set; } = true;
}

/// <summary>Sends invoice PDFs by email over SMTP (FR-BIL-08).</summary>
public sealed class SmtpEmailSender(IOptions<SmtpOptions> options) : IEmailSender
{
    private readonly SmtpOptions _o = options.Value;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_o.Host);

    public async Task SendAsync(string to, string subject, string body, RenderedFile? attachment, CancellationToken ct)
    {
        var message = new MimeMessage();
        message.From.Add(MailboxAddress.Parse(_o.From));
        message.To.Add(MailboxAddress.Parse(to));
        message.Subject = subject;
        var builder = new BodyBuilder { TextBody = body };
        if (attachment is not null) builder.Attachments.Add(attachment.FileName, attachment.Content, ContentType.Parse(attachment.ContentType));
        message.Body = builder.ToMessageBody();
        using var client = new SmtpClient();
        await client.ConnectAsync(_o.Host, _o.Port, _o.UseStartTls ? SecureSocketOptions.StartTls : SecureSocketOptions.Auto, ct);
        if (!string.IsNullOrEmpty(_o.Username)) await client.AuthenticateAsync(_o.Username, _o.Password, ct);
        await client.SendAsync(message, ct);
        await client.DisconnectAsync(true, ct);
    }
}

public sealed class SmsOptions
{
    public const string Section = "Sms";
    /// <summary>HTTP endpoint of the SMS gateway. The message is POSTed as form fields "to" and "text", plus "token".</summary>
    public string? GatewayUrl { get; set; }
    public string? Token { get; set; }
}

/// <summary>Sends SMS through a generic HTTP gateway (Nepali gateways such as Sparrow SMS accept form posts).</summary>
public sealed class HttpSmsSender(HttpClient http, IOptions<SmsOptions> options, ILogger<HttpSmsSender> log) : ISmsSender
{
    private readonly SmsOptions _o = options.Value;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_o.GatewayUrl);

    public async Task SendAsync(string phone, string message, CancellationToken ct)
    {
        var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["to"] = phone, ["text"] = message, ["token"] = _o.Token ?? "" });
        using var response = await http.PostAsync(_o.GatewayUrl, form, ct);
        if (!response.IsSuccessStatusCode)
        {
            log.LogWarning("SMS gateway returned {Status}", (int)response.StatusCode);
            throw new Domain.Common.DomainException("The SMS gateway did not accept the message.");
        }
    }
}
