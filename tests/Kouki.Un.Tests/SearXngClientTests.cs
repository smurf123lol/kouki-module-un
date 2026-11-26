using System.Net;
using Kouki.Un.WebSearch;
using Microsoft.Extensions.Options;
using Xunit;

namespace Kouki.Tests;

public sealed class SearXngClientTests
{
    private sealed class MockHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> handlerFunc)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(handlerFunc(request));
        }
    }

    [Fact]
    public async Task SearchAsync_EmptyOrWhitespaceQuery_ReturnsEmpty()
    {
        var handler = new MockHttpMessageHandler(_ => throw new InvalidOperationException("Should not be called"));
        using var httpClient = new HttpClient(handler);
        var client = new SearXngClient(httpClient);

        var res1 = await client.SearchAsync("");
        var res2 = await client.SearchAsync("   ");
        var res3 = await client.SearchAsync(null!);

        Assert.Empty(res1);
        Assert.Empty(res2);
        Assert.Empty(res3);
    }

    [Fact]
    public async Task SearchAsync_Success_ParsesSnippetsAndDecodesHtml()
    {
        const string jsonResponse = """
        {
            "query": "kouki architecture",
            "number_of_results": 2,
            "results": [
                {
                    "title": "Kouki &amp; Architecture &quot;Overview&quot;",
                    "url": "https://example.org/kouki",
                    "content": "Kouki is a &lt;modular&gt; voice assistant.",
                    "engine": "duckduckgo",
                    "score": 2.5
                },
                {
                    "title": "Second Result",
                    "url": "https://example.org/second",
                    "content": "More details here.",
                    "engine": "google",
                    "score": 1.1
                }
            ]
        }
        """;

        HttpRequestMessage? capturedRequest = null;
        var handler = new MockHttpMessageHandler(req =>
        {
            capturedRequest = req;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(jsonResponse, System.Text.Encoding.UTF8, "application/json")
            };
        });

        using var httpClient = new HttpClient(handler);
        var options = new SearXngOptions
        {
            BaseUrl = "http://localhost:8888",
            DefaultLanguage = "ru",
            MaxResults = 5
        };
        var client = new SearXngClient(httpClient, Options.Create(options));

        var results = await client.SearchAsync("kouki architecture", limit: 5);

        Assert.NotNull(capturedRequest);
        Assert.Contains("/search?q=", capturedRequest!.RequestUri!.OriginalString);
        Assert.Contains("format=json", capturedRequest.RequestUri.OriginalString);
        Assert.Contains("language=ru", capturedRequest.RequestUri.OriginalString);

        Assert.Equal(2, results.Count);

        var first = results[0];
        Assert.Equal("Kouki & Architecture \"Overview\"", first.Title);
        Assert.Equal("https://example.org/kouki", first.Url);
        Assert.Equal("Kouki is a <modular> voice assistant.", first.Content);
        Assert.Equal("duckduckgo", first.Engine);
        Assert.Equal(2.5, first.Score);

        var second = results[1];
        Assert.Equal("Second Result", second.Title);
        Assert.Equal("https://example.org/second", second.Url);
        Assert.Equal("More details here.", second.Content);
        Assert.Equal("google", second.Engine);
        Assert.Equal(1.1, second.Score);
    }

    [Fact]
    public async Task SearchAsync_RespectsLimit()
    {
        const string jsonResponse = """
        {
            "results": [
                { "title": "1", "url": "http://1", "content": "c1" },
                { "title": "2", "url": "http://2", "content": "c2" },
                { "title": "3", "url": "http://3", "content": "c3" }
            ]
        }
        """;

        var handler = new MockHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(jsonResponse, System.Text.Encoding.UTF8, "application/json")
        });

        using var httpClient = new HttpClient(handler);
        var client = new SearXngClient(httpClient);

        var results = await client.SearchAsync("test", limit: 2);

        Assert.Equal(2, results.Count);
        Assert.Equal("1", results[0].Title);
        Assert.Equal("2", results[1].Title);
    }

    [Fact]
    public async Task SearchAsync_EmptyResultsArray_ReturnsEmptyList()
    {
        const string jsonResponse = """
        {
            "query": "unknown",
            "results": []
        }
        """;

        var handler = new MockHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(jsonResponse, System.Text.Encoding.UTF8, "application/json")
        });

        using var httpClient = new HttpClient(handler);
        var client = new SearXngClient(httpClient);

        var results = await client.SearchAsync("unknown");

        Assert.Empty(results);
    }

    [Fact]
    public async Task SearchAsync_HttpError_ThrowsSearXngException()
    {
        var handler = new MockHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)
        {
            ReasonPhrase = "Internal Server Error"
        });

        using var httpClient = new HttpClient(handler);
        var client = new SearXngClient(httpClient);

        var ex = await Assert.ThrowsAsync<SearXngException>(() => client.SearchAsync("fail"));
        Assert.Contains("HTTP 500", ex.Message);
    }

    [Fact]
    public async Task SearchAsync_InvalidJson_ThrowsSearXngException()
    {
        var handler = new MockHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("not json", System.Text.Encoding.UTF8, "application/json")
        });

        using var httpClient = new HttpClient(handler);
        var client = new SearXngClient(httpClient);

        var ex = await Assert.ThrowsAsync<SearXngException>(() => client.SearchAsync("invalid"));
        Assert.Contains("Failed to parse", ex.Message);
    }
}
