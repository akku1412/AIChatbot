using System.ComponentModel.DataAnnotations;

namespace ChatGPTClone.Api.Configuration;

/// <summary>Which email sender is used. Bound from "Email".</summary>
public sealed class EmailOptions
{
    public const string SectionName = "Email";

    public const string Smtp = "Smtp";
    public const string Brevo = "Brevo";
    public const string Gmail = "Gmail";

    /// <summary>
    /// "Smtp" (default, e.g. Gmail with an App Password), "Gmail" (Gmail API over HTTPS, free) or "Brevo"
    /// (HTTPS API). Use Gmail or Brevo on hosts that block outgoing SMTP ports, such as Render's free plan.
    /// </summary>
    public string Provider { get; init; } = Smtp;

    public bool UsesBrevo => string.Equals(Provider, Brevo, StringComparison.OrdinalIgnoreCase);
    public bool UsesGmail => string.Equals(Provider, Gmail, StringComparison.OrdinalIgnoreCase);
    public bool UsesSmtp => string.Equals(Provider, Smtp, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Gmail API (https://developers.google.com/gmail/api) with an OAuth refresh token for the gmail.send scope.
/// Bound from "GmailApi"; only read when Email:Provider is Gmail. Run set-gmail-render.cmd once to create the token.
/// </summary>
public sealed class GmailApiOptions
{
    public const string SectionName = "GmailApi";

    [Required]
    public string ClientId { get; init; } = string.Empty;

    [Required]
    public string ClientSecret { get; init; } = string.Empty;

    [Required]
    public string RefreshToken { get; init; } = string.Empty;

    /// <summary>The Gmail account that approved access (the API only sends as that account).</summary>
    [Required, EmailAddress]
    public string FromEmail { get; init; } = string.Empty;

    [Required]
    public string FromName { get; init; } = "AIChat";

    [Required, Url]
    public string TokenEndpoint { get; init; } = "https://oauth2.googleapis.com/token";

    [Required, Url]
    public string SendEndpoint { get; init; } = "https://gmail.googleapis.com/gmail/v1/users/me/messages/send";

    [Range(1, 120)]
    public int TimeoutSeconds { get; init; } = 20;
}

/// <summary>
/// Brevo's transactional email API (https://developers.brevo.com). Bound from "Brevo"; only read when
/// Email:Provider is Brevo. ApiKey comes from user secrets or environment variables, never appsettings.json.
/// </summary>
public sealed class BrevoOptions
{
    public const string SectionName = "Brevo";

    [Required]
    public string ApiKey { get; init; } = string.Empty;

    /// <summary>Must be a sender verified in Brevo (Senders, domains &amp; dedicated IPs → Senders).</summary>
    [Required, EmailAddress]
    public string FromEmail { get; init; } = string.Empty;

    [Required]
    public string FromName { get; init; } = "AIChat";

    [Required, Url]
    public string Endpoint { get; init; } = "https://api.brevo.com/v3/smtp/email";

    [Range(1, 120)]
    public int TimeoutSeconds { get; init; } = 20;
}
