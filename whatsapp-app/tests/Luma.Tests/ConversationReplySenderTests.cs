using System.Net;
using Luma.Api.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Luma.Tests;

public sealed class ConversationReplySenderTests
{
    [Fact]
    public async Task Calendar_dates_are_sent_as_text_never_guessed_as_an_OTP()
    {
        var handler = new Capture();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["Twilio:AccountSid"] = "ACoffline", ["Twilio:AuthToken"] = "offline", ["Twilio:WhatsAppFrom"] = "whatsapp:+14155238886",
            ["Twilio:TemplateAccountVerification"] = "HXold" }).Build();
        var sender = new TwilioWhatsAppTextSender(new HttpClient(handler), config, NullLogger<TwilioWhatsAppTextSender>.Instance);
        await sender.SendTextAsync("+5511999991111", "Seu calendário: https://ia-luma.com.br/calendario?month=2026-11 e DPP em 20/05/2027");
        Assert.Contains("Body=", handler.Body);
        Assert.DoesNotContain("ContentSid", handler.Body);
    }

    private sealed class Capture : HttpMessageHandler
    {
        public string Body { get; private set; } = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Body = await request.Content!.ReadAsStringAsync(ct);
            return new(HttpStatusCode.Created) { Content = new StringContent("{\"sid\":\"SMoffline\"}") };
        }
    }
}
