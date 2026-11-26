using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace Kouki.Un.WebSearch;

/// <summary>
/// Реализация HTTP-клиента к локальному агрегатору SearXNG.
/// </summary>
public sealed class SearXngClient : ISearXngClient
{
    private readonly HttpClient _httpClient;
    private readonly SearXngOptions _options;

    public SearXngClient(HttpClient httpClient, IOptions<SearXngOptions>? options = null)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _options = options?.Value ?? new SearXngOptions();
    }

    public SearXngClient(HttpClient httpClient, SearXngOptions options)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SearXngResult>> SearchAsync(
        string query,
        int? limit = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return Array.Empty<SearXngResult>();
        }

        var maxResults = limit ?? _options.MaxResults;
        if (maxResults <= 0)
        {
            return Array.Empty<SearXngResult>();
        }

        var baseUrl = _options.BaseUrl?.TrimEnd('/') ?? "http://127.0.0.1:8888";
        var language = string.IsNullOrWhiteSpace(_options.DefaultLanguage) ? "ru" : _options.DefaultLanguage;
        var requestUrl = $"{baseUrl}/search?q={Uri.EscapeDataString(query.Trim())}&format=json&language={Uri.EscapeDataString(language)}";

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(_options.TimeoutSeconds));

        HttpResponseMessage response;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, requestUrl);
            response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new SearXngException($"SearXNG search timed out after {_options.TimeoutSeconds}s.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new SearXngException($"Failed to connect to SearXNG at {baseUrl}: {ex.Message}", ex);
        }
        catch (Exception ex) when (ex is not SearXngException)
        {
            throw new SearXngException($"Unexpected error while querying SearXNG: {ex.Message}", ex);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                throw new SearXngException(
                    $"SearXNG returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}) for query '{query}'.");
            }

            var contentStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            JsonNode? rootNode;
            try
            {
                rootNode = await JsonNode.ParseAsync(contentStream, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                throw new SearXngException($"Failed to parse SearXNG JSON response: {ex.Message}", ex);
            }

            if (rootNode is null)
            {
                return Array.Empty<SearXngResult>();
            }

            var resultsNode = rootNode["results"] as JsonArray;
            if (resultsNode is null || resultsNode.Count == 0)
            {
                return Array.Empty<SearXngResult>();
            }

            var list = new List<SearXngResult>(Math.Min(resultsNode.Count, maxResults));
            foreach (var item in resultsNode)
            {
                if (item is null)
                {
                    continue;
                }

                var title = WebUtility.HtmlDecode(item["title"]?.GetValue<string>() ?? "").Trim();
                var url = item["url"]?.GetValue<string>()?.Trim() ?? "";
                var content = WebUtility.HtmlDecode(item["content"]?.GetValue<string>() ?? "").Trim();
                var engine = item["engine"]?.GetValue<string>()?.Trim();

                double? score = null;
                if (item["score"] is JsonNode scoreNode && scoreNode.AsValue().TryGetValue<double>(out var scoreVal))
                {
                    score = scoreVal;
                }

                // Пропускаем пустые сниппеты
                if (string.IsNullOrEmpty(title) && string.IsNullOrEmpty(content))
                {
                    continue;
                }

                list.Add(new SearXngResult(title, url, content, engine, score));
                if (list.Count >= maxResults)
                {
                    break;
                }
            }

            return list;
        }
    }
}
