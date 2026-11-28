using System.Net;
using Luma.Api.Services;
using Luma.Api.Services.Assistant;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Luma.Tests;

public sealed class ProviderResponseMatrixTests
{
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"status\":\"completed\"}")]
    [InlineData("{\"status\":\"in_progress\",\"output\":[]}")]
    [InlineData("{\"status\":\"completed\",\"output\":null}")]
    [InlineData("{\"status\":\"completed\",\"output\":[{}]}")]
    [InlineData("{\"status\":\"completed\",\"output\":[{\"type\":\"message\"}]}")]
    [InlineData("{\"status\":\"completed\",\"output\":[{\"type\":\"message\",\"content\":[{\"type\":\"output_text\",\"text\":null}]}]}")]
    [InlineData("{\"status\":\"completed\",\"output\":[],\"usage\":{\"input_tokens\":\"wrong\"}}")]
    public async Task Incomplete_or_malformed_success_responses_are_classified_as_invalid_data(string body)
    {
        var model = Model(new Handler(HttpStatusCode.OK, body));
        await Assert.ThrowsAsync<InvalidDataException>(() => model.CompleteAsync([], [], false, default));
    }

    [Theory]
    [InlineData(401)]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(503)]
    public async Task Provider_HTTP_failures_are_explicit_and_never_expose_provider_body(int status)
    {
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => Model(new Handler((HttpStatusCode)status, "sensitive-provider-body"))
            .CompleteAsync([], [], false, default));
        Assert.DoesNotContain("sensitive", error.Message);
        Assert.Contains(status.ToString(), error.Message);
    }

    private static OpenAiAssistantModel Model(HttpMessageHandler handler) => new(new HttpClient(handler),
        Options.Create(new OpenAiOptions { ApiKey = "synthetic-key" }), NullLogger<OpenAiAssistantModel>.Instance);
    private sealed class Handler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
    }
}
