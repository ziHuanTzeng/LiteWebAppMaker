using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LiteWebApp.Shared.Services;

public sealed record SiteMetadata(string NormalizedUrl, string Title, byte[]? IconBytes);

public static partial class SiteMetadataFetcher
{
    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 5
        };

        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(10)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        return client;
    }

    public static string NormalizeUrl(string rawInput)
    {
        var trimmed = rawInput.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            throw new ArgumentException("請輸入有效的網址。");
        }

        if (!trimmed.Contains("://", StringComparison.Ordinal))
        {
            trimmed = "https://" + trimmed;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(uri.Host))
        {
            throw new ArgumentException("網址格式無效，請輸入 http:// 或 https:// 網址。");
        }

        return uri.AbsoluteUri;
    }

    public static async Task<SiteMetadata> FetchAsync(string rawUrl, CancellationToken ct = default)
    {
        var normalized = NormalizeUrl(rawUrl);
        var baseUri = new Uri(normalized);
        var fallbackTitle = FormatHostAsTitle(baseUri.Host);
        string title = fallbackTitle;
        var iconCandidates = new List<(string Url, int Priority)>();

        try
        {
            using var response = await Http.GetAsync(baseUri, HttpCompletionOption.ResponseHeadersRead, ct);
            var finalUri = response.RequestMessage?.RequestUri ?? baseUri;
            var contentType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;

            if (response.IsSuccessStatusCode && contentType.Contains("html", StringComparison.OrdinalIgnoreCase))
            {
                // Only read first 256 KB to stay lightweight on low-end devices
                var html = await ReadPartialTextAsync(response.Content, 256 * 1024, ct);

                var parsedTitle = ExtractTitle(html);
                if (!string.IsNullOrWhiteSpace(parsedTitle))
                {
                    title = parsedTitle;
                }

                // Parse <link> icon tags
                foreach (Match match in LinkTagRegex().Matches(html))
                {
                    var tag = match.Value;
                    var rel = ExtractAttr(tag, "rel");
                    var href = ExtractAttr(tag, "href");
                    if (string.IsNullOrWhiteSpace(rel) || string.IsNullOrWhiteSpace(href))
                    {
                        continue;
                    }

                    if (!Uri.TryCreate(finalUri, WebUtility.HtmlDecode(href), out var resolved))
                    {
                        continue;
                    }

                    if (rel.Equals("manifest", StringComparison.OrdinalIgnoreCase))
                    {
                        var manifestIcons = await TryFetchManifestIconsAsync(resolved, ct);
                        iconCandidates.AddRange(manifestIcons);
                        continue;
                    }

                    if (rel.Contains("apple-touch-icon", StringComparison.OrdinalIgnoreCase))
                    {
                        iconCandidates.Add((resolved.AbsoluteUri, 100));
                    }
                    else if (rel.Contains("icon", StringComparison.OrdinalIgnoreCase))
                    {
                        int priority = resolved.AbsolutePath.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? 90
                            : resolved.AbsolutePath.EndsWith(".ico", StringComparison.OrdinalIgnoreCase) ? 75
                            : resolved.AbsolutePath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) ? 10
                            : 60;
                        iconCandidates.Add((resolved.AbsoluteUri, priority));
                    }
                }
            }

            // Always include standard /favicon.ico fallback
            iconCandidates.Add((new Uri(finalUri, "/favicon.ico").AbsoluteUri, 50));
        }
        catch
        {
            iconCandidates.Add((new Uri(baseUri, "/favicon.ico").AbsoluteUri, 50));
        }

        byte[]? iconBytes = null;
        foreach (var candidate in iconCandidates
            .DistinctBy(c => c.Url, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(c => c.Priority))
        {
            if (candidate.Url.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
            {
                continue; // System.Drawing cannot decode SVG directly; try raster first
            }

            iconBytes = await TryDownloadImageAsync(candidate.Url, ct);
            if (iconBytes is not null)
            {
                break;
            }
        }

        return new SiteMetadata(normalized, title, iconBytes);
    }

    private static async Task<List<(string Url, int Priority)>> TryFetchManifestIconsAsync(Uri manifestUri, CancellationToken ct)
    {
        var list = new List<(string Url, int Priority)>();
        try
        {
            using var resp = await Http.GetAsync(manifestUri, ct);
            if (!resp.IsSuccessStatusCode) return list;

            var json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("icons", out var icons) && icons.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in icons.EnumerateArray())
                {
                    if (!item.TryGetProperty("src", out var srcProp)) continue;
                    var src = srcProp.GetString();
                    if (string.IsNullOrWhiteSpace(src)) continue;
                    if (!Uri.TryCreate(manifestUri, src, out var iconUri)) continue;

                    int score = 95;
                    if (item.TryGetProperty("sizes", out var sizesProp))
                    {
                        var sizes = sizesProp.GetString() ?? "";
                        if (sizes.Contains("192") || sizes.Contains("256") || sizes.Contains("512"))
                        {
                            score = 120;
                        }
                    }

                    if (!iconUri.AbsolutePath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
                    {
                        list.Add((iconUri.AbsoluteUri, score));
                    }
                }
            }
        }
        catch
        {
            // Ignore manifest failures
        }
        return list;
    }

    private static async Task<byte[]?> TryDownloadImageAsync(string url, CancellationToken ct)
    {
        try
        {
            using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode) return null;

            var mediaType = resp.Content.Headers.ContentType?.MediaType ?? string.Empty;
            if (mediaType.Contains("svg", StringComparison.OrdinalIgnoreCase) ||
                mediaType.Contains("html", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
            if (bytes.Length < 32 || bytes.Length > 4 * 1024 * 1024)
            {
                return null;
            }

            return bytes;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<string> ReadPartialTextAsync(HttpContent content, int maxBytes, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct);
        var buffer = new byte[maxBytes];
        int totalRead = 0;
        while (totalRead < maxBytes)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(totalRead, maxBytes - totalRead), ct);
            if (read == 0) break;
            totalRead += read;
        }
        return System.Text.Encoding.UTF8.GetString(buffer, 0, totalRead);
    }

    private static string? ExtractTitle(string html)
    {
        var titleMatch = TitleTagRegex().Match(html);
        if (titleMatch.Success)
        {
            var raw = WebUtility.HtmlDecode(titleMatch.Groups[1].Value).Trim();
            raw = WhitespaceRegex().Replace(raw, " ");
            if (!string.IsNullOrWhiteSpace(raw))
            {
                return raw.Length > 60 ? raw[..60].Trim() : raw;
            }
        }
        return null;
    }

    private static string? ExtractAttr(string tag, string attrName)
    {
        var m = Regex.Match(tag, $@"\b{attrName}\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+))", RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        return m.Groups[1].Success ? m.Groups[1].Value
            : m.Groups[2].Success ? m.Groups[2].Value
            : m.Groups[3].Value;
    }

    private static string FormatHostAsTitle(string host)
    {
        var clean = host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host;
        var first = clean.Split('.')[0];
        return string.IsNullOrEmpty(first) ? "WebApp" : char.ToUpperInvariant(first[0]) + first[1..];
    }

    [GeneratedRegex(@"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex TitleTagRegex();

    [GeneratedRegex(@"<link\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex LinkTagRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}
