using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using ChatGPTClone.Api.Configuration;
using ChatGPTClone.Api.Interfaces;
using Microsoft.Extensions.Options;
using MimeKit;

namespace ChatGPTClone.Api.Services;

/// <summary>
/// Sends email through the Gmail API over HTTPS (free, from the Gmail account that approved access), for hosts that
/// block outgoing SMTP ports (Render's free plan blocks 25, 465 and 587). Uses a long-lived OAuth refresh token for
/// the gmail.send scope and caches the short-lived access token.
/// </summary>
public sealed class GmailApiEmailSender(
    HttpClient http,
    IOptions<GmailApiOptions> options,
    TimeProvider time,
    ILogger<GmailApiEmailSender> logger) : IEmailSender
{
    // The access token is shared by every request (the sender is a typed HttpClient, created per use).
    private static readonly SemaphoreSlim TokenLock = new(1, 1);
    private static string? _accessToken;
    private static DateTimeOffset _accessTokenExpiresAt;

    public async Task SendAsync(string toEmail, string toName, string subject, string htmlBody, string textBody,
        CancellationToken cancellationToken)
    {
        var settings = options.Value;

        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(settings.FromName, settings.FromEmail));
        message.To.Add(new MailboxAddress(toName, toEmail));
        message.Subject = subject;
        message.Body = new BodyBuilder { HtmlBody = htmlBody, TextBody = textBody }.ToMessageBody();

        using var mime = new MemoryStream();
        await message.WriteToAsync(mime, cancellationToken);
        var raw = Convert.ToBase64String(mime.ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
        try
        {
            var accessToken = await GetAccessTokenAsync(settings, timeout.Token);

            using var request = new HttpRequestMessage(HttpMethod.Post, settings.SendEndpoint)
            {
                Content = JsonContent.Create(new SendRequest(raw)),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

            using var response = await http.SendAsync(request, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                {
                    _accessToken = null; // fetch a fresh one next time
                }
                var error = await response.Content.ReadAsStringAsync(CancellationToken.None);
                logger.LogError("Email delivery via the Gmail API failed: HTTP {Status} {Error}",
                    (int)response.StatusCode, Truncate(error));
                throw new EmailDeliveryException($"The Gmail API returned HTTP {(int)response.StatusCode}.",
                    new HttpRequestException(error));
            }
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError("Email delivery via the Gmail API failed: no response within {Seconds}s", settings.TimeoutSeconds);
            throw new EmailDeliveryException("The Gmail API did not respond in time.", ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException)
        {
            logger.LogError("Email delivery via the Gmail API failed: {ErrorType} {Message}", ex.GetType().Name, ex.Message);
            throw new EmailDeliveryException("Could not reach the Gmail API.", ex);
        }
    }

    private async Task<string> GetAccessTokenAsync(GmailApiOptions settings, CancellationToken cancellationToken)
    {
        await TokenLock.WaitAsync(cancellationToken);
        try
        {
            if (_accessToken is not null && time.GetUtcNow() < _accessTokenExpiresAt)
            {
                return _accessToken;
            }

            using var response = await http.PostAsync(settings.TokenEndpoint, new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token",
                    ["client_id"] = settings.ClientId,
                    ["client_secret"] = settings.ClientSecret,
                    ["refresh_token"] = settings.RefreshToken,
                }), cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                // e.g. invalid_grant: the refresh token was revoked or expired; run set-gmail-render.cmd again.
                var error = await response.Content.ReadAsStringAsync(CancellationToken.None);
                logger.LogError("Gmail API sign-in failed: HTTP {Status} {Error}", (int)response.StatusCode, Truncate(error));
                throw new EmailDeliveryException($"Google refused the refresh token (HTTP {(int)response.StatusCode}).",
                    new HttpRequestException(error));
            }

            var token = await response.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken)
                        ?? throw new HttpRequestException("Empty token response.");
            _accessToken = token.AccessToken;
            // Refresh a minute early so a token never expires mid-send.
            _accessTokenExpiresAt = time.GetUtcNow().AddSeconds(Math.Max(0, token.ExpiresIn - 60));
            return _accessToken;
        }
        finally
        {
            TokenLock.Release();
        }
    }

    /// <summary>For tests: forget the cached access token.</summary>
    internal static void ResetTokenCache() => _accessToken = null;

    private static string Truncate(string text) => text.Length > 300 ? text[..300] : text;

    private sealed record SendRequest([property: JsonPropertyName("raw")] string Raw);

    private sealed record TokenResponse(
        [property: JsonPropertyName("access_token")] string AccessToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn);
}
