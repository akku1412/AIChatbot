using System.Net.Http.Json;
using System.Text.Json.Serialization;
using ChatGPTClone.Api.Configuration;
using ChatGPTClone.Api.Interfaces;
using Microsoft.Extensions.Options;

namespace ChatGPTClone.Api.Services;

/// <summary>
/// Sends email through Brevo's HTTPS API instead of SMTP, for hosts that block outgoing SMTP ports
/// (Render's free plan blocks 25, 465 and 587). The API key stays on the server.
/// </summary>
public sealed class BrevoEmailSender(
    HttpClient http,
    IOptions<BrevoOptions> options,
    ILogger<BrevoEmailSender> logger) : IEmailSender
{
    public async Task SendAsync(string toEmail, string toName, string subject, string htmlBody, string textBody,
        CancellationToken cancellationToken)
    {
        var settings = options.Value;

        var payload = new BrevoRequest(
            new BrevoContact(settings.FromEmail, settings.FromName),
            [new BrevoContact(toEmail, string.IsNullOrWhiteSpace(toName) ? null : toName)],
            subject, htmlBody, textBody);

        using var request = new HttpRequestMessage(HttpMethod.Post, settings.Endpoint)
        {
            Content = JsonContent.Create(payload),
        };
        request.Headers.Add("api-key", settings.ApiKey);
        request.Headers.Accept.ParseAdd("application/json");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
        try
        {
            using var response = await http.SendAsync(request, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                // Brevo's error body names the problem (unverified sender, unrecognised IP, bad key) and never
                // contains the key or the message body; cap it anyway.
                var error = await response.Content.ReadAsStringAsync(CancellationToken.None);
                logger.LogError("Email delivery via Brevo failed: HTTP {Status} {Error}",
                    (int)response.StatusCode, error.Length > 300 ? error[..300] : error);
                throw new EmailDeliveryException($"Brevo returned HTTP {(int)response.StatusCode}.",
                    new HttpRequestException(error));
            }
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError("Email delivery via Brevo failed: no response within {Seconds}s", settings.TimeoutSeconds);
            throw new EmailDeliveryException("Brevo did not respond in time.", ex);
        }
        catch (HttpRequestException ex)
        {
            logger.LogError("Email delivery via Brevo failed: {ErrorType} {Message}", ex.GetType().Name, ex.Message);
            throw new EmailDeliveryException("Could not reach Brevo.", ex);
        }
    }

    private sealed record BrevoContact(
        [property: JsonPropertyName("email")] string Email,
        [property: JsonPropertyName("name"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Name);

    private sealed record BrevoRequest(
        [property: JsonPropertyName("sender")] BrevoContact Sender,
        [property: JsonPropertyName("to")] IReadOnlyList<BrevoContact> To,
        [property: JsonPropertyName("subject")] string Subject,
        [property: JsonPropertyName("htmlContent")] string HtmlContent,
        [property: JsonPropertyName("textContent")] string TextContent);
}
