using System.Net;
using System.Text;
using FlowPilot.Api.Agents;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace FlowPilot.Api.Tests;

public sealed class AiServiceTests
{
    [Fact]
    public async Task StructuredSummarisationParsesJsonAndRecordsProviderUsage()
    {
        const string response = "{\"choices\":[{\"message\":{\"content\":\"{\\\"summary\\\":\\\"Two invoices need review.\\\",\\\"keyPoints\\\":[\\\"Invoice A\\\",\\\"Invoice B\\\"]}\"}}],\"usage\":{\"prompt_tokens\":31,\"completion_tokens\":14}}";
        var handler = new StubHandler(response);
        var factory = new StubClientFactory(handler);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["OpenAI:ApiKey"] = "test-key" }).Build();
        var service = new AgentService(factory, configuration);

        var result = await service.TransformAsync("summarize", "Two invoices need review.", [], CancellationToken.None);

        Assert.Equal("Two invoices need review.", result.Data["summary"]!.GetValue<string>());
        Assert.Equal(31, result.InputTokens);
        Assert.Equal(14, result.OutputTokens);
        Assert.Equal(HttpMethod.Post, handler.Method);
        Assert.Equal("https://api.openai.com/v1/chat/completions", handler.Url);
    }

    private sealed class StubClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class StubHandler(string response) : HttpMessageHandler
    {
        public HttpMethod? Method { get; private set; }
        public string? Url { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Method = request.Method;
            Url = request.RequestUri?.ToString();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response, Encoding.UTF8, "application/json") });
        }
    }
}
