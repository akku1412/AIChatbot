using System.Net;
using System.Text;
using System.Text.Json;
using ChatGPTClone.Api.Configuration;
using ChatGPTClone.Api.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ChatGPTClone.Api.Tests.Unit;

public class BrevoEmailSenderTests
{
    private sealed class FakeBrevo(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }
        public string? RequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            RequestBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            return respond();
        }
    }

    private static BrevoEmailSender Sender(HttpMessageHandler handler) =>
        new(new HttpClient(handler),
            Options.Create(new BrevoOptions { ApiKey = "xkeysib-test", FromEmail = "sender@example.test", FromName = "AIChat" }),
            NullLogger<BrevoEmailSender>.Instance);

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task Sends_the_message_with_the_key_in_the_header()
    {
        var handler = new FakeBrevo(() => Json(HttpStatusCode.Created, """{"messageId":"<1@brevo>"}"""));

        await Sender(handler).SendAsync("user@example.test", "Asha", "Your code", "<p>123456</p>", "123456",
            CancellationToken.None);

        Assert.Equal(HttpMethod.Post, handler.Request!.Method);
        Assert.Equal("https://api.brevo.com/v3/smtp/email", handler.Request.RequestUri!.ToString());
        Assert.Equal("xkeysib-test", handler.Request.Headers.GetValues("api-key").Single());
        Assert.DoesNotContain("xkeysib-test", handler.RequestBody); // the key is only in the header

        var sent = JsonDocument.Parse(handler.RequestBody!).RootElement;
        Assert.Equal("sender@example.test", sent.GetProperty("sender").GetProperty("email").GetString());
        Assert.Equal("AIChat", sent.GetProperty("sender").GetProperty("name").GetString());
        var to = sent.GetProperty("to")[0];
        Assert.Equal("user@example.test", to.GetProperty("email").GetString());
        Assert.Equal("Asha", to.GetProperty("name").GetString());
        Assert.Equal("Your code", sent.GetProperty("subject").GetString());
        Assert.Equal("<p>123456</p>", sent.GetProperty("htmlContent").GetString());
        Assert.Equal("123456", sent.GetProperty("textContent").GetString());
    }

    [Fact]
    public async Task An_empty_recipient_name_is_left_out()
    {
        var handler = new FakeBrevo(() => Json(HttpStatusCode.Created, "{}"));

        await Sender(handler).SendAsync("user@example.test", "", "s", "h", "t", CancellationToken.None);

        var to = JsonDocument.Parse(handler.RequestBody!).RootElement.GetProperty("to")[0];
        Assert.False(to.TryGetProperty("name", out _));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task A_rejected_send_throws_EmailDeliveryException(HttpStatusCode status)
    {
        var handler = new FakeBrevo(() => Json(status, """{"code":"unauthorized","message":"Key not found"}"""));

        await Assert.ThrowsAsync<EmailDeliveryException>(() =>
            Sender(handler).SendAsync("user@example.test", "", "s", "h", "t", CancellationToken.None));
    }

    [Fact]
    public async Task An_unreachable_service_throws_EmailDeliveryException()
    {
        var handler = new FakeBrevo(() => throw new HttpRequestException("No such host"));

        await Assert.ThrowsAsync<EmailDeliveryException>(() =>
            Sender(handler).SendAsync("user@example.test", "", "s", "h", "t", CancellationToken.None));
    }
}
