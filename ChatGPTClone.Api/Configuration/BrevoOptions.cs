using System.ComponentModel.DataAnnotations;

namespace ChatGPTClone.Api.Configuration;

/// <summary>Which email sender is used. Bound from "Email".</summary>
public sealed class EmailOptions
{
    public const string SectionName = "Email";

    public const string Smtp = "Smtp";
    public const string Brevo = "Brevo";

    /// <summary>
    /// "Smtp" (default, e.g. Gmail with an App Password) or "Brevo" (HTTPS API). Use Brevo on hosts that block
    /// outgoing SMTP ports, such as Render's free plan.
    /// </summary>
    public string Provider { get; init; } = Smtp;

    public bool UsesBrevo => string.Equals(Provider, Brevo, StringComparison.OrdinalIgnoreCase);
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
