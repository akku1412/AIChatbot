using System.Net;
using System.Text;
using System.Text.Json;
using ChatGPTClone.Api.Configuration;
using ChatGPTClone.Api.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MimeKit;

namespace ChatGPTClone.Api.Tests.Unit;

// The access token cache is static: run these one at a time.
[Collection(nameof(GmailApiEmailSenderTests))]
public class GmailApiEmailSenderTests
{
    private sealed class FakeGoogle(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls.Add((request, await request.Content!.ReadAsStringAsync(cancellationToken)));
            return respond(request);
        }
    }

    private static readonly GmailApiOptions Settings = new()
    {
        ClientId = "client-id", ClientSecret = "client-secret", RefreshToken = "refresh-token",
        FromEmail = "sender@example.test", FromName = "AIChat",
    };

    private static GmailApiEmailSender Sender(HttpMessageHandler handler)
    {
        GmailApiEmailSender.ResetTokenCache();
        return new(new HttpClient(handler), Options.Create(Settings), TimeProvider.System,
            NullLogger<GmailApiEmailSender>.Instance);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Google(HttpRequestMessage request) =>
        request.RequestUri!.Host == "oauth2.googleapis.com"
            ? Json(HttpStatusCode.OK, """{"access_token":"ya29.token","expires_in":3599,"token_type":"Bearer"}""")
            : Json(HttpStatusCode.OK, """{"id":"18c","threadId":"18c","labelIds":["SENT"]}""");

    [Fact]
    public async Task Exchanges_the_refresh_token_then_sends_the_message_as_raw_mime()
    {
        var handler = new FakeGoogle(Google);

        await Sender(handler).SendAsync("user@example.test", "Asha", "Your code", "<p>123456</p>", "123456",
            CancellationToken.None);

        Assert.Equal(2, handler.Calls.Count);
        var (tokenRequest, tokenBody) = handler.Calls[0];
        Assert.Equal("https://oauth2.googleapis.com/token", tokenRequest.RequestUri!.ToString());
        Assert.Contains("grant_type=refresh_token", tokenBody);
        Assert.Contains("refresh_token=refresh-token", tokenBody);

        var (sendRequest, sendBody) = handler.Calls[1];
        Assert.Equal("https://gmail.googleapis.com/gmail/v1/users/me/messages/send", sendRequest.RequestUri!.ToString());
        Assert.Equal("Bearer", sendRequest.Headers.Authorization!.Scheme);
        Assert.Equal("ya29.token", sendRequest.Headers.Authorization.Parameter);

        var raw = JsonDocument.Parse(sendBody).RootElement.GetProperty("raw").GetString()!;
        Assert.DoesNotContain('+', raw); // base64url
        Assert.DoesNotContain('/', raw);
        var padded = raw.Replace('-', '+').Replace('_', '/');
        padded += new string('=', (4 - padded.Length % 4) % 4);
        var message = MimeMessage.Load(new MemoryStream(Convert.FromBase64String(padded)));
        Assert.Equal("sender@example.test", ((MailboxAddress)message.From[0]).Address);
        Assert.Equal("user@example.test", ((MailboxAddress)message.To[0]).Address);
        Assert.Equal("Your code", message.Subject);
        Assert.Contains("123456", message.TextBody);
        Assert.Contains("<p>123456</p>", message.HtmlBody);
    }

    [Fact]
    public async Task The_access_token_is_reused_for_the_next_email()
    {
        var handler = new FakeGoogle(Google);
        var sender = Sender(handler);

        await sender.SendAsync("a@example.test", "", "s", "h", "t", CancellationToken.None);
        await sender.SendAsync("b@example.test", "", "s", "h", "t", CancellationToken.None);

        Assert.Equal(1, handler.Calls.Count(c => c.Request.RequestUri!.Host == "oauth2.googleapis.com"));
        Assert.Equal(2, handler.Calls.Count(c => c.Request.RequestUri!.Host == "gmail.googleapis.com"));
    }

    [Fact]
    public async Task A_revoked_refresh_token_throws_EmailDeliveryException()
    {
        var handler = new FakeGoogle(_ => Json(HttpStatusCode.BadRequest, """{"error":"invalid_grant"}"""));

        await Assert.ThrowsAsync<EmailDeliveryException>(() =>
            Sender(handler).SendAsync("user@example.test", "", "s", "h", "t", CancellationToken.None));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task A_rejected_send_throws_EmailDeliveryException(HttpStatusCode status)
    {
        var handler = new FakeGoogle(request => request.RequestUri!.Host == "oauth2.googleapis.com"
            ? Google(request)
            : Json(status, """{"error":{"code":403,"message":"nope"}}"""));

        await Assert.ThrowsAsync<EmailDeliveryException>(() =>
            Sender(handler).SendAsync("user@example.test", "", "s", "h", "t", CancellationToken.None));
    }

    [Fact]
    public async Task An_unreachable_service_throws_EmailDeliveryException()
    {
        var handler = new FakeGoogle(_ => throw new HttpRequestException("No such host"));

        await Assert.ThrowsAsync<EmailDeliveryException>(() =>
            Sender(handler).SendAsync("user@example.test", "", "s", "h", "t", CancellationToken.None));
    }
}
