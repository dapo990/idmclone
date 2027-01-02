using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using IdmClone.Core.Models;

namespace IdmClone.Core.Engine;

public sealed class ProbeResult
{
    public string FinalUrl { get; init; } = string.Empty;
    public string FileName { get; init; } = "download.bin";
    public long? TotalBytes { get; init; }
    public bool SupportsRange { get; init; }
    public string? ContentType { get; init; }
    public string MediaType { get; init; } = "Direct";
    public DownloadCategory Category { get; init; } = DownloadCategory.General;
}

public sealed class HttpMetadataProber
{
    private static readonly Dictionary<string, string> MimeToExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        ["application/zip"] = ".zip",
        ["application/x-zip-compressed"] = ".zip",
        ["application/x-rar-compressed"] = ".rar",
        ["application/x-7z-compressed"] = ".7z",
        ["application/pdf"] = ".pdf",
        ["application/octet-stream"] = ".bin",
        ["application/x-msdownload"] = ".exe",
        ["video/mp4"] = ".mp4",
        ["video/webm"] = ".webm",
        ["video/x-matroska"] = ".mkv",
        ["audio/mpeg"] = ".mp3",
        ["audio/mp4"] = ".m4a",
        ["audio/aac"] = ".aac",
        ["audio/ogg"] = ".ogg",
        ["application/vnd.apple.mpegurl"] = ".m3u8",
        ["application/x-mpegurl"] = ".m3u8",
        ["image/png"] = ".png",
        ["image/jpeg"] = ".jpg",
        ["text/plain"] = ".txt"
    };

    private readonly HttpClient _httpClient;

    public HttpMetadataProber(HttpClient? httpClient = null)
    {
        _httpClient = httpClient ?? CreateDefaultHttpClient();
    }

    public static HttpClient CreateDefaultHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.None,
            MaxAutomaticRedirections = 10,
            MaxConnectionsPerServer = 32,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            KeepAlivePingPolicy = HttpKeepAlivePingPolicy.WithActiveRequests,
            KeepAlivePingDelay = TimeSpan.FromSeconds(15),
            KeepAlivePingTimeout = TimeSpan.FromSeconds(10)
        };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
        return client;
    }

    public async Task<ProbeResult> ProbeAsync(
        string url,
        IReadOnlyDictionary<string, string>? headers = null,
        string? suggestedFileName = null,
        CancellationToken ct = default)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("Only HTTP and HTTPS URLs are supported.", nameof(url));
        }

        string finalUrl = url;
        long? totalBytes = null;
        bool supportsRange = false;
        string? contentType = null;
        string? contentDispositionFileName = null;
        bool needRangeProbe = true;

        // 1) Try HEAD request
        try
        {
            using var headReq = BuildRequest(HttpMethod.Head, uri, headers);
            using var headResp = await _httpClient.SendAsync(headReq, HttpCompletionOption.ResponseHeadersRead, ct);
            finalUrl = headResp.RequestMessage?.RequestUri?.ToString() ?? finalUrl;

            if (headResp.IsSuccessStatusCode)
            {
                contentType = headResp.Content.Headers.ContentType?.MediaType;
                contentDispositionFileName = ExtractFileNameFromContentDisposition(headResp.Content.Headers);
                totalBytes = headResp.Content.Headers.ContentLength;
                supportsRange = HasAcceptRangesBytes(headResp.Headers);

                if (totalBytes.HasValue && supportsRange)
                {
                    needRangeProbe = false;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // HEAD is often blocked or unsupported; fall through to ranged GET.
        }

        // 2) Try GET with Range: bytes=0-0 if we still need size or range support confirmation
        if (needRangeProbe)
        {
            try
            {
                using var getReq = BuildRequest(HttpMethod.Get, new Uri(finalUrl), headers);
                getReq.Headers.Range = new RangeHeaderValue(0, 0);

                using var getResp = await _httpClient.SendAsync(getReq, HttpCompletionOption.ResponseHeadersRead, ct);
                finalUrl = getResp.RequestMessage?.RequestUri?.ToString() ?? finalUrl;

                if (getResp.IsSuccessStatusCode || getResp.StatusCode == HttpStatusCode.PartialContent)
                {
                    contentType ??= getResp.Content.Headers.ContentType?.MediaType;
                    contentDispositionFileName ??= ExtractFileNameFromContentDisposition(getResp.Content.Headers);

                    if (getResp.StatusCode == HttpStatusCode.PartialContent)
                    {
                        supportsRange = true;
                        if (getResp.Content.Headers.ContentRange?.Length is long crLen)
                        {
                            totalBytes = crLen;
                        }
                        else if (TryParseContentRangeTotal(getResp.Content.Headers, out long parsedTotal))
                        {
                            totalBytes = parsedTotal;
                        }
                    }
                    else
                    {
                        supportsRange = HasAcceptRangesBytes(getResp.Headers);
                        totalBytes ??= getResp.Content.Headers.ContentLength;
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Keep whatever metadata we already got; downloader can still try direct GET.
            }
        }

        string fileName = ResolveFileName(suggestedFileName, contentDispositionFileName, finalUrl, contentType);
        bool isHls = IsHls(finalUrl, fileName, contentType);
        if (isHls && !fileName.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
        {
            var baseName = Path.GetFileNameWithoutExtension(fileName);
            fileName = (string.IsNullOrWhiteSpace(baseName) ? "video" : baseName) + ".mp4";
        }

        return new ProbeResult
        {
            FinalUrl = finalUrl,
            FileName = fileName,
            TotalBytes = totalBytes,
            SupportsRange = supportsRange && !isHls,
            ContentType = contentType,
            MediaType = isHls ? "Hls" : "Direct",
            Category = isHls ? DownloadCategory.Video : CategoryClassifier.FromFileName(fileName)
        };
    }

    internal static HttpRequestMessage BuildRequest(
        HttpMethod method,
        Uri uri,
        IReadOnlyDictionary<string, string>? headers)
    {
        var req = new HttpRequestMessage(method, uri);
        bool hasUserAgent = false;

        if (headers != null)
        {
            foreach (var kvp in headers)
            {
                if (string.IsNullOrWhiteSpace(kvp.Key) || string.IsNullOrWhiteSpace(kvp.Value))
                    continue;

                if (kvp.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase))
                    hasUserAgent = true;

                req.Headers.TryAddWithoutValidation(kvp.Key, kvp.Value);
            }
        }

        if (!hasUserAgent)
        {
            req.Headers.TryAddWithoutValidation("User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        }

        return req;
    }

    private static bool HasAcceptRangesBytes(HttpResponseHeaders headers)
    {
        if (!headers.TryGetValues("Accept-Ranges", out var values))
            return false;

        return values.Any(v => v.Contains("bytes", StringComparison.OrdinalIgnoreCase));
    }

    private static bool TryParseContentRangeTotal(HttpContentHeaders headers, out long total)
    {
        total = -1;
        if (!headers.TryGetValues("Content-Range", out var values))
            return false;

        foreach (var v in values)
        {
            var match = Regex.Match(v, @"bytes\s+\d+-\d+/(\d+)", RegexOptions.IgnoreCase);
            if (match.Success && long.TryParse(match.Groups[1].Value, out total))
                return true;
        }
        return false;
    }

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly Regex Rfc5987ValueRegex = new(@"^([^']*)'[^']*'(.*)$", RegexOptions.Compiled);
    private static readonly Regex RawFileNameStarRegex = new(@"filename\*\s*=\s*([^;\r\n]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex RawFileNameRegex = new(@"(?:^|[;\s])filename\s*=\s*(""(?:[^""\\]|\\.)*""|[^;\r\n]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Rfc2047AdjacentSpaceRegex = new(@"(?<=\?=)\s+(?==\?)", RegexOptions.Compiled);
    private static readonly Regex Rfc2047WordRegex = new(@"=\?([^?]+)\?([BbQq])\?([^?]*)\?=", RegexOptions.Compiled);
    private static readonly Regex PercentEncodedRegex = new(@"%[0-9A-Fa-f]{2}", RegexOptions.Compiled);

    private static string? ExtractFileNameFromContentDisposition(HttpContentHeaders contentHeaders)
    {
        var cd = contentHeaders.ContentDisposition;
        string? raw = null;

        if (!string.IsNullOrWhiteSpace(cd?.FileNameStar))
        {
            raw = cd.FileNameStar;
        }
        else if (contentHeaders.TryGetValues("Content-Disposition", out var rawValues))
        {
            foreach (var headerValue in rawValues)
            {
                var starMatch = RawFileNameStarRegex.Match(headerValue);
                if (starMatch.Success)
                {
                    raw = starMatch.Groups[1].Value;
                    break;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(raw) && !string.IsNullOrWhiteSpace(cd?.FileName))
        {
            raw = cd.FileName;
        }

        if (string.IsNullOrWhiteSpace(raw) && contentHeaders.TryGetValues("Content-Disposition", out var fallbackValues))
        {
            foreach (var headerValue in fallbackValues)
            {
                var plainMatch = RawFileNameRegex.Match(headerValue);
                if (plainMatch.Success)
                {
                    raw = plainMatch.Groups[1].Value;
                    break;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(raw))
            return null;

        string decoded = DecodeFileNameCandidate(raw);
        return SanitizeFileName(decoded);
    }

    public static string? ExtractFileNameFromRawContentDisposition(string? rawHeader)
    {
        if (string.IsNullOrWhiteSpace(rawHeader))
            return null;

        string? raw = null;
        var starMatch = RawFileNameStarRegex.Match(rawHeader);
        if (starMatch.Success)
        {
            raw = starMatch.Groups[1].Value;
        }
        else
        {
            var plainMatch = RawFileNameRegex.Match(rawHeader);
            if (plainMatch.Success)
            {
                raw = plainMatch.Groups[1].Value;
            }
        }

        if (string.IsNullOrWhiteSpace(raw))
            return null;

        return SanitizeFileName(DecodeFileNameCandidate(raw));
    }

    public static string DecodeFileNameCandidate(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        string value = raw.Trim();
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
        {
            value = value[1..^1].Replace("\\\"", "\"").Replace("\\\\", "\\");
        }

        // RFC 5987 ext-value: charset'lang'percent-encoded-value
        var rfc5987 = Rfc5987ValueRegex.Match(value);
        if (rfc5987.Success)
        {
            string charset = rfc5987.Groups[1].Value.Trim();
            string encoded = rfc5987.Groups[2].Value.Trim();
            value = DecodePercentEncodedBytes(encoded, ResolveEncoding(charset));
            return TryFixLatin1Utf8Mojibake(value);
        }

        value = DecodeRfc2047(value);

        if (PercentEncodedRegex.IsMatch(value))
        {
            try
            {
                value = Uri.UnescapeDataString(value);
            }
            catch
            {
                // Keep value as-is on malformed percent escapes
            }
        }

        return TryFixLatin1Utf8Mojibake(value);
    }

    public static string DecodeRfc2047(string input)
    {
        if (string.IsNullOrEmpty(input) || !input.Contains("=?", StringComparison.Ordinal))
            return input;

        string collapsed = Rfc2047AdjacentSpaceRegex.Replace(input, string.Empty);
        return Rfc2047WordRegex.Replace(collapsed, match =>
        {
            try
            {
                var encoding = ResolveEncoding(match.Groups[1].Value);
                string mode = match.Groups[2].Value;
                string payload = match.Groups[3].Value;

                byte[] bytes = string.Equals(mode, "B", StringComparison.OrdinalIgnoreCase)
                    ? Convert.FromBase64String(payload)
                    : DecodeQuotedPrintableHeader(payload);

                return encoding.GetString(bytes);
            }
            catch
            {
                return match.Value;
            }
        });
    }

    public static string TryFixLatin1Utf8Mojibake(string input)
    {
        if (string.IsNullOrEmpty(input))
            return input;

        bool hasHighByte = false;
        foreach (char ch in input)
        {
            if (ch > 0xFF)
                return input;
            if (ch >= 0x80)
                hasHighByte = true;
        }

        if (!hasHighByte)
            return input;

        try
        {
            byte[] bytes = Encoding.Latin1.GetBytes(input);
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return input;
        }
    }

    private static string DecodePercentEncodedBytes(string input, Encoding encoding)
    {
        var bytes = new List<byte>(input.Length);
        for (int i = 0; i < input.Length; i++)
        {
            if (input[i] == '%' && i + 2 < input.Length &&
                TryParseHexByte(input[i + 1], input[i + 2], out byte b))
            {
                bytes.Add(b);
                i += 2;
            }
            else if (input[i] <= 0xFF)
            {
                bytes.Add((byte)input[i]);
            }
            else
            {
                bytes.AddRange(encoding.GetBytes(input[i].ToString()));
            }
        }

        return encoding.GetString(bytes.ToArray());
    }

    private static byte[] DecodeQuotedPrintableHeader(string input)
    {
        var bytes = new List<byte>(input.Length);
        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];
            if (c == '_')
            {
                bytes.Add((byte)' ');
            }
            else if (c == '=' && i + 2 < input.Length &&
                     TryParseHexByte(input[i + 1], input[i + 2], out byte b))
            {
                bytes.Add(b);
                i += 2;
            }
            else
            {
                bytes.Add((byte)c);
            }
        }

        return bytes.ToArray();
    }

    private static bool TryParseHexByte(char hi, char lo, out byte value)
    {
        int h = Uri.FromHex(hi);
        int l = Uri.FromHex(lo);
        if (h < 0 || l < 0)
        {
            value = 0;
            return false;
        }
        value = (byte)((h << 4) | l);
        return true;
    }

    private static Encoding ResolveEncoding(string charset)
    {
        if (string.IsNullOrWhiteSpace(charset))
            return Encoding.UTF8;

        try
        {
            return Encoding.GetEncoding(charset.Trim());
        }
        catch
        {
            return Encoding.UTF8;
        }
    }

    public static string ResolveFileName(
        string? suggestedFileName,
        string? contentDispositionFileName,
        string finalUrl,
        string? contentType)
    {
        string? candidate = !string.IsNullOrWhiteSpace(contentDispositionFileName)
            ? contentDispositionFileName
            : !string.IsNullOrWhiteSpace(suggestedFileName)
                ? SanitizeFileName(DecodeFileNameCandidate(suggestedFileName))
                : null;

        if (string.IsNullOrWhiteSpace(candidate) && Uri.TryCreate(finalUrl, UriKind.Absolute, out var uri))
        {
            var seg = uri.Segments.LastOrDefault()?.Trim('/');
            if (!string.IsNullOrWhiteSpace(seg))
            {
                candidate = SanitizeFileName(DecodeFileNameCandidate(seg));
            }
        }

        if (string.IsNullOrWhiteSpace(candidate))
            candidate = "download";

        if (string.IsNullOrEmpty(Path.GetExtension(candidate)) &&
            !string.IsNullOrWhiteSpace(contentType) &&
            MimeToExtension.TryGetValue(contentType, out var ext))
        {
            candidate += ext;
        }

        return SanitizeFileName(candidate) ?? "download.bin";
    }

    public static string? SanitizeFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;

        var cleaned = Path.GetFileName(name.Trim());
        foreach (var ch in Path.GetInvalidFileNameChars())
        {
            cleaned = cleaned.Replace(ch, '_');
        }

        cleaned = cleaned.Trim().Normalize(NormalizationForm.FormC);
        return string.IsNullOrWhiteSpace(cleaned) ? null : cleaned;
    }

    private static bool IsHls(string url, string fileName, string? contentType)
    {
        if (!string.IsNullOrWhiteSpace(contentType) &&
            (contentType.Contains("mpegurl", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (Uri.TryCreate(url, UriKind.Absolute, out var u) &&
            u.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return fileName.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase);
    }
}
