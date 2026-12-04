using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace PhantomHaze;

// API Gateway carries HazeGate v1 requests to the Lambda fetcher in aws/hazegate.
internal static class HazeGateConnection
{
    private const string BuiltInEndpoint = "https://60939ctxr8.execute-api.ap-southeast-2.amazonaws.com/hazegate";
    private const string BuiltInToken = "Qvhv3QAJ83bJmcFVqr9B4BhtxYMjsfkwHhn37YAbP8Ad09tc";

    public static string Address { get; } =
        Environment.GetEnvironmentVariable("HAZEGATE_ENDPOINT")?.Trim() is { Length: > 0 } endpoint
            ? endpoint : BuiltInEndpoint;

    // Keep the bundled token paired with its gateway. Other deployments supply their own token.
    public static string Token => Address == BuiltInEndpoint
        ? BuiltInToken : Environment.GetEnvironmentVariable("HAZEGATE_TOKEN")?.Trim() ?? string.Empty;
}

/// <summary>The HazeGate protocol (Settings -> General -> Web View protocol).</summary>
internal sealed class HazeGateWebProtocol : WebProtocol
{
    public HazeGateWebProtocol(bool scriptsEnabled)
    {
        ScriptsEnabled = scriptsEnabled;
    }

    public bool ScriptsEnabled { get; }

    public override string Id => WebProtocolCatalog.HazeGateId;

    public override string DisplayName => "HazeGate";

    public override string Description =>
        "Sends each address to the HazeGate AWS Lambda function, which downloads the page together with its stylesheets and " +
        "scripts and sends everything back; PhantomHaze then draws it like the HTMLRenderer protocol does (with its " +
        "JavaScript and modern CSS support). Images and the page's own requests go through the function too, so the " +
        "sites you visit see the AWS connection.";

    public override WebProtocolFeatures Features => RenderedWebProtocolPage.GetFeatures(ScriptsEnabled);

    public override string Signature => $"{Id}|{(ScriptsEnabled ? "scripts" : "no-scripts")}";

    /// <summary>Every page, image and request goes through the function: PhantomHaze never contacts the sites itself.</summary>
    public override bool LoadsPagesDirectly => false;

    public override WebProtocolPage CreatePage(IWebProtocolHost host) =>
        new RenderedWebProtocolPage(this, host, new HazeGatePageTransport(HazeGateConnection.Address, HazeGateConnection.Token, ScriptsEnabled), ScriptsEnabled);
}

/// <summary>Something went wrong between PhantomHaze and the HazeGate function (the message is for people).</summary>
internal sealed class HazeGateException : Exception
{
    public HazeGateException(string message, int statusCode = 0, HazeGateUsage? quota = null)
        : base(message)
    {
        StatusCode = statusCode;
        Quota = quota;
    }

    /// <summary>The function's HTTP status, or 0 when it could not be reached.</summary>
    public int StatusCode { get; }
    public HazeGateUsage? Quota { get; }
}

/// <summary>A request to the HazeGate function (version 1 of its protocol).</summary>
internal sealed class HazeGateRequest
{
    public HazeGateRequest(string mode, string url)
    {
        Mode = mode;
        Url = url;
    }

    /// <summary>"page" (the page, plus its stylesheets and scripts when <see cref="Bundle"/> is set) or "resource".</summary>
    public string Mode { get; }
    public string Url { get; }
    public string Method { get; init; } = "GET";
    public byte[]? Body { get; init; }
    public string? ContentType { get; init; }
    public string? Cookie { get; init; }
    public string? Referrer { get; init; }
    public string Accept { get; init; } = "*/*";
    public IReadOnlyList<KeyValuePair<string, string>>? Headers { get; init; }
    public bool Bundle { get; init; }
    public string? Continuation { get; init; }
    public int MaximumBytes { get; init; } = 8 * 1024 * 1024;

    public byte[] ToJson()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("v", 1);
            writer.WriteString("mode", Mode);
            writer.WriteString("url", Url);
            writer.WriteString("method", Method);
            if (Continuation is not null) writer.WriteString("continuation", Continuation);
            if (Body is not null)
            {
                writer.WriteBase64String("body", Body);
            }

            if (!string.IsNullOrWhiteSpace(ContentType))
            {
                writer.WriteString("contentType", ContentType);
            }

            if (!string.IsNullOrEmpty(Cookie))
            {
                writer.WriteString("cookie", Cookie);
            }

            if (!string.IsNullOrEmpty(Referrer))
            {
                writer.WriteString("referrer", Referrer);
            }

            writer.WriteString("userAgent", PageEngineDefaults.UserAgent);
            writer.WriteString("acceptLanguage", RenderedPageEnvironment.AcceptLanguage);
            writer.WriteString("accept", Accept);
            if (Headers is { Count: > 0 })
            {
                writer.WriteStartObject("headers");
                foreach ((string name, string value) in Headers)
                {
                    writer.WriteString(name, value);
                }

                writer.WriteEndObject();
            }

            writer.WriteBoolean("bundle", Bundle);
            writer.WriteNumber("maxBytes", MaximumBytes);
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }
}

/// <summary>A downloaded part of a page in a HazeGate answer.</summary>
internal sealed class HazeGateResource
{
    public string Url { get; init; } = string.Empty;
    public string FinalUrl { get; init; } = string.Empty;
    public IReadOnlyList<string> Redirects { get; init; } = Array.Empty<string>();
    public int Status { get; init; }
    public string ContentType { get; init; } = string.Empty;
    public byte[] Body { get; init; } = Array.Empty<byte>();
    public bool CookieFree { get; init; }
}

/// <summary>The HazeGate function's answer: the response of the address (redirects are not followed) and, for pages, its parts.</summary>
internal sealed class HazeGateResponse
{
    public string Url { get; init; } = string.Empty;
    public int Status { get; init; }
    public string StatusText { get; init; } = string.Empty;
    public string ContentType { get; init; } = string.Empty;
    public string? Location { get; init; }
    public IReadOnlyList<string> SetCookies { get; init; } = Array.Empty<string>();
    public IReadOnlyList<KeyValuePair<string, string>> Headers { get; init; } = Array.Empty<KeyValuePair<string, string>>();
    public byte[] Body { get; init; } = Array.Empty<byte>();
    public IReadOnlyList<HazeGateResource> Resources { get; init; } = Array.Empty<HazeGateResource>();

    public string? Continuation { get; init; }
    public HazeGateUsage? Quota { get; init; }

    internal static HazeGateUsage? ReadQuota(JsonElement root)
    {
        if (!root.TryGetProperty("quota", out var quota) || quota.ValueKind != JsonValueKind.Object) return null;
        LoadWindow? Read(string name, int limit, TimeSpan period)
        {
            if (!quota.TryGetProperty(name, out var item) || item.ValueKind != JsonValueKind.Object ||
                !item.TryGetProperty("used", out var count) || count.ValueKind != JsonValueKind.Number || !count.TryGetInt32(out int used) ||
                !item.TryGetProperty("nextMs", out var ms) || ms.ValueKind != JsonValueKind.Number || !ms.TryGetInt32(out int next) ||
                used < 0 || used > limit || next < 0 || next > period.TotalMilliseconds) return null;
            return new LoadWindow(used, limit, DateTimeOffset.UtcNow.AddMilliseconds(next));
        }
        return Read("short", HazeGateQuota.ShortLimit, HazeGateQuota.ShortPeriod) is { } shortWindow &&
            Read("long", HazeGateQuota.LongLimit, HazeGateQuota.LongPeriod) is { } longWindow ? new(shortWindow, longWindow) : null;
    }

    public static HazeGateResponse Parse(byte[] json)
    {
        using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new HazeGateException("The HazeGate function sent an answer PhantomHaze does not understand.");
        }

        int status = GetInt(root, "status");
        if (GetInt(root, "v") != 1 || status is < 100 or > 599)
        {
            throw new HazeGateException("The gateway did not return a HazeGate v1 page or resource response.");
        }

        var resources = new List<HazeGateResource>();
        if (root.TryGetProperty("resources", out JsonElement list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in list.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                if (item.TryGetProperty("error", out _) || GetBody(item) is not { } resourceBody)
                    continue;
                string url = GetString(item, "url");
                resources.Add(new HazeGateResource
                {
                    Url = url,
                    FinalUrl = GetString(item, "finalUrl") is { Length: > 0 } finalUrl ? finalUrl : url,
                    Redirects = GetStrings(item, "redirects"),
                    Status = GetInt(item, "status"),
                    ContentType = GetString(item, "contentType"),
                    Body = resourceBody,
                    CookieFree = item.TryGetProperty("cookieFree", out var cookieFree) && cookieFree.ValueKind == JsonValueKind.True,
                });
            }
        }

        var headers = new List<KeyValuePair<string, string>>();
        if (root.TryGetProperty("headers", out JsonElement headerList) && headerList.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement pair in headerList.EnumerateArray())
            {
                if (pair.ValueKind == JsonValueKind.Array && pair.GetArrayLength() == 2 &&
                    pair[0].ValueKind == JsonValueKind.String && pair[1].ValueKind == JsonValueKind.String)
                {
                    headers.Add(new KeyValuePair<string, string>(pair[0].GetString()!, pair[1].GetString()!));
                }
            }
        }

        return new HazeGateResponse
        {
            Quota = ReadQuota(root),
            Continuation = root.TryGetProperty("continuation", out var ticket) && ticket.ValueKind == JsonValueKind.String ? ticket.GetString() : null,
            Url = GetString(root, "url"),
            Status = status,
            StatusText = GetString(root, "statusText"),
            ContentType = GetString(root, "contentType"),
            Location = GetString(root, "location") is { Length: > 0 } location ? location : null,
            SetCookies = GetStrings(root, "setCookies"),
            Headers = headers,
            Body = GetBody(root) ?? throw new HazeGateException("The HazeGate function returned a missing or unreadable response body."),
            Resources = resources,
        };
    }

    private static string GetString(JsonElement element, string name)
    {
        return element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty;
    }

    private static int GetInt(JsonElement element, string name)
    {
        return element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number) ? number : 0;
    }

    private static IReadOnlyList<string> GetStrings(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<string>();
        }

        return value.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString() ?? string.Empty).ToList();
    }

    /// <summary>Text that is valid UTF-8 comes as "text" (smaller than Base64), anything else as "body" (Base64).</summary>
    private static byte[]? GetBody(JsonElement element)
    {
        if (element.TryGetProperty("text", out JsonElement text) && text.ValueKind == JsonValueKind.String)
        {
            return Encoding.UTF8.GetBytes(text.GetString() ?? string.Empty);
        }

        if (element.TryGetProperty("body", out JsonElement body) && body.ValueKind == JsonValueKind.String && body.TryGetBytesFromBase64(out byte[]? bytes))
        {
            return bytes;
        }

        return null;
    }
}

/// <summary>Talks to HazeGate functions.</summary>
internal static class HazeGateClient
{
    private const int MaximumAnswerBytes = 64 * 1024 * 1024;

    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        MaxConnectionsPerServer = 12,
    })
    {
        // Allow time for the gateway request and a Lambda cold start.
        Timeout = TimeSpan.FromSeconds(100),
        MaxResponseContentBufferSize = MaximumAnswerBytes,
    };

    public static HttpRequestMessage CreateRequest(string address, string token, HazeGateRequest request)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var endpoint) || endpoint.Scheme != Uri.UriSchemeHttps ||
            endpoint.UserInfo.Length != 0 || string.IsNullOrEmpty(token))
        {
            throw new HazeGateException("Set HAZEGATE_ENDPOINT to the HTTPS gateway address and HAZEGATE_TOKEN to its access token, then restart PhantomHaze.");
        }

        byte[] body = request.ToJson();
        // Account for JSON escaping when API Gateway embeds the request in a Lambda event.
        if (body.Length > 4 * 1024 * 1024)
        {
            throw new HazeGateException("This request exceeds the HazeGate upload limit.", 413);
        }

        var message = new HttpRequestMessage(HttpMethod.Post, endpoint);
        AddHeaders(message, token);
        message.Content = new ByteArrayContent(body);
        message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        return message;
    }

    public static async Task<HazeGateResponse> SendAsync(HttpRequestMessage message, CancellationToken cancellationToken)
    {
        byte[] answer;
        HttpStatusCode status;
        try
        {
            using HttpResponseMessage response = await Client.SendAsync(message, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
            status = response.StatusCode;
            answer = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new HazeGateException("The HazeGate function did not answer in time.");
        }
        catch (HttpRequestException ex)
        {
            throw new HazeGateException($"The HazeGate function could not be reached: {ex.Message}");
        }

        if (status != HttpStatusCode.OK)
        {
            HazeGateUsage? quota = null;
            if (status == HttpStatusCode.TooManyRequests)
            {
                try
                {
                    using var error = JsonDocument.Parse(answer);
                    if (error.RootElement.ValueKind == JsonValueKind.Object &&
                        HazeGateResponse.ReadQuota(error.RootElement) is { } usage &&
                        usage.BlockedUntil > DateTimeOffset.UtcNow)
                    {
                        quota = usage;
                    }
                }
                catch (JsonException) { /* Generic API Gateway throttling has no page quota. */ }
            }
            throw new HazeGateException(DescribeFailure((int)status, answer), (int)status, quota);
        }

        try
        {
            return HazeGateResponse.Parse(answer);
        }
        catch (JsonException)
        {
            throw new HazeGateException("The HazeGate function sent an answer PhantomHaze does not understand. Is the address the HazeGate function's?");
        }
    }

    public static async Task<HazeGateUsage?> ReadUsageAsync(CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(HazeGateConnection.Address, UriKind.Absolute, out var endpoint) ||
            endpoint.Scheme != Uri.UriSchemeHttps || endpoint.UserInfo.Length != 0 || HazeGateConnection.Token.Length == 0) return null;
        using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
        AddHeaders(request, HazeGateConnection.Token);
        request.Headers.Add("X-HazeGate-Usage", "1");
        using var response = await Client.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode) return null;
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken));
        return json.RootElement.ValueKind == JsonValueKind.Object ? HazeGateResponse.ReadQuota(json.RootElement) : null;
    }

    private static void AddHeaders(HttpRequestMessage message, string token)
    {
        message.Headers.TryAddWithoutValidation("User-Agent", "PhantomHaze/" + (AppVersionInfo.Tag?.VersionNumber ?? "1"));
        message.Headers.Accept.ParseAdd("application/json");
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    private static string DescribeFailure(int status, byte[] answer)
    {
        string? detail = null;
        try
        {
            using JsonDocument document = JsonDocument.Parse(answer);
            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("error", out JsonElement error) &&
                error.ValueKind == JsonValueKind.String)
            {
                detail = error.GetString();
            }
        }
        catch (JsonException)
        {
            // Not a HazeGate answer.
        }

        return status switch
        {
            401 or 403 when detail is null =>
                "The gateway refused the request. Check HAZEGATE_ENDPOINT and HAZEGATE_TOKEN.",
            404 => "The gateway route was not found. Check HAZEGATE_ENDPOINT.",
            429 => "The HazeGate function is busy (too many requests). Try again in a moment.",
            503 => "The HazeGate function is not running. Try again in a moment.",
            _ when detail is not null => detail,
            _ => $"The HazeGate function answered with an error (HTTP {status}).",
        };
    }
}

/// <summary>
/// The HazeGate protocol's way of downloading: everything goes through the HazeGate function. Redirects are followed
/// here, one request per step, so every address is checked against web.block before the function is asked for it.
/// Cookies are kept for the session (in memory only) and sent to the function only for requests to the page's own site.
/// </summary>
internal sealed class HazeGatePageTransport : IRenderedPageTransport
{
    private const int MaximumDocumentBytes = 10 * 1024 * 1024;
    private const int MaximumRedirects = 10;
    private const int MaximumResourceRedirects = 5;

    private readonly string _address;
    private readonly string _token;
    private readonly bool _scriptsEnabled;
    private readonly SemaphoreSlim _resourceGate = new(6, 6);
    private volatile WebRequestRules _rules = WebRequestRules.None;
    private volatile Dictionary<string, HazeGateResource> _bundle = new(StringComparer.Ordinal);
    private CancellationTokenSource? _documentCancellation;

    public HazeGatePageTransport(string address, string token, bool scriptsEnabled)
    {
        _address = address;
        _token = token;
        _scriptsEnabled = scriptsEnabled;
        (Cookies, Storage) = RenderedPageSessionData.Get("hazegate|" + address);
    }

    public string ProtocolName => "HazeGate";

    public CookieContainer Cookies { get; }

    public PageSessionStorage Storage { get; }

    public void UseRules(WebRequestRules rules)
    {
        _rules = rules;
        // An inspector save starts a new document without downloading a bundle. Its resources use the current rules.
        _bundle = new Dictionary<string, HazeGateResource>(StringComparer.Ordinal);
    }

    public void CancelDocument()
    {
        try
        {
            _documentCancellation?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // That download already finished.
        }
    }

    public async Task<FetchedDocument> FetchDocumentAsync(PageRequest request, IWebProtocolHost host, string folder, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(request.Url, UriKind.Absolute, out Uri? requested) || !WebProtocolPage.IsWebAddress(request.Url))
        {
            throw new HtmlRendererLoadException("The HazeGate protocol only opens http:// and https:// addresses.");
        }

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _documentCancellation = cancellation;
        try
        {
            string fragment = requested.Fragment;
            string method = request.Method;
            byte[]? body = request.Body;
            string? contentType = request.ContentType;
            string? referrer = request.Referrer;
            string current = requested.GetLeftPart(UriPartial.Query);
            long reservation = 0;
            string? continuation = null;
            for (int redirects = 0; ; redirects++)
            {
                if (_rules.IsBlocked(current, out string blockedBy))
                {
                    host.Log($"HazeGate did not open {WebPageSession.LogText(current, 220)}: it is blocked by {blockedBy}.");
                    return FetchedDocument.FromMessage(HtmlRendererDocumentBuilder.BuildMessagePage(current, "Blocked by an extension", $"This address is blocked by {blockedBy}.", isSuccess: false));
                }

                var address = new Uri(current);
                HazeGateResponse response;
                try
                {
                    using var message = HazeGateClient.CreateRequest(_address, _token, new HazeGateRequest("page", current)
                    {
                        Method = method,
                        Body = body,
                        ContentType = contentType,
                        Cookie = Cookies.GetCookieHeader(address) is { Length: > 0 } cookie ? cookie : null,
                        Referrer = referrer,
                        Accept = PageEngineDefaults.AcceptHtml,
                        Continuation = continuation,
                        // With block rules, each resource and redirect needs approval before the gateway fetches it.
                        Bundle = _scriptsEnabled && !_rules.HasBlockRules,
                        MaximumBytes = MaximumDocumentBytes,
                    });
                    cancellation.Token.ThrowIfCancellationRequested();
                    if (redirects == 0) reservation = host.HazeGateQuota.Reserve(request);
                    response = await HazeGateClient.SendAsync(message, cancellation.Token);
                }
                catch (HazeGateException ex) when (ex.Quota is { } usage)
                {
                    cancellation.Token.ThrowIfCancellationRequested();
                    host.HazeGateQuota.ObserveGateway(usage, redirects == 0 ? reservation : 0);
                    var pending = new PageRequest(current + fragment) { Method = method, Body = body, ContentType = contentType, Referrer = referrer };
                    throw new HazeGateWaitException(usage, pending);
                }
                catch (HazeGateException ex)
                {
                    throw new HtmlRendererLoadException(ex.Message);
                }

                cancellation.Token.ThrowIfCancellationRequested();
                if (response.Quota is { } usageNow) host.HazeGateQuota.ObserveGateway(usageNow);
                continuation = response.Continuation;
                StoreCookies(address, response.SetCookies);
                if (response.Status is 301 or 302 or 303 or 307 or 308 && response.Location is string location)
                {
                    if (redirects >= MaximumRedirects)
                    {
                        throw new HtmlRendererLoadException("The page redirected too many times.");
                    }

                    if (!Uri.TryCreate(address, location, out Uri? next) || !WebProtocolPage.IsWebAddress(next.AbsoluteUri))
                    {
                        throw new HtmlRendererLoadException($"The page redirected to an address that is not a web page: {WebPageSession.LogText(location, 200)}");
                    }

                    // Like browsers: 303 (and 301/302 after a form) continue with GET; 307 and 308 repeat the request.
                    if (HtmlRendererResources.RedirectsToGet(response.Status, method))
                    {
                        method = "GET";
                        body = null;
                        contentType = null;
                    }

                    referrer = current;
                    current = next.GetLeftPart(UriPartial.Query);
                    if (next.Fragment.Length > 0)
                    {
                        fragment = next.Fragment;
                    }

                    continue;
                }

                // The stylesheets and scripts the function downloaded with the page; parts at blocked addresses (or that
                // were redirected through one) are left out, so the page engine never uses them.
                var bundle = new Dictionary<string, HazeGateResource>(StringComparer.Ordinal);
                foreach (HazeGateResource resource in response.Resources)
                {
                    if (resource.Status is < 100 or > 599 || !WebProtocolPage.IsWebAddress(resource.Url) ||
                        !WebProtocolPage.IsWebAddress(resource.FinalUrl) ||
                        _rules.IsBlocked(resource.Url, out _) || _rules.IsBlocked(resource.FinalUrl, out _) ||
                        resource.Redirects.Any(hop => _rules.IsBlocked(hop, out _)))
                    {
                        continue;
                    }

                    bundle[resource.Url] = resource;
                }

                _bundle = bundle;
                return new FetchedDocument(current + fragment, response.Status, response.ContentType, response.Body);
            }
        }
        finally
        {
            if (ReferenceEquals(_documentCancellation, cancellation))
            {
                _documentCancellation = null;
            }
        }
    }

    public async Task<PageResource?> FetchAsync(PageResourceRequest request, CancellationToken cancellationToken)
    {
        // Stylesheets and scripts usually came with the page.
        cancellationToken.ThrowIfCancellationRequested();
        if (request.Kind is (PageResourceKind.StyleSheet or PageResourceKind.Script) &&
            request.Method == "GET" && request.Body is null &&
            _bundle.TryGetValue(request.Url, out var bundled) &&
            (!request.SendCookies || (bundled.CookieFree && bundled.Redirects.Count == 0 &&
                Cookies.GetCookieHeader(new Uri(request.Url)).Length == 0)))
        {
            return bundled.Body.Length <= request.MaximumBytes
                ? new PageResource(bundled.FinalUrl, bundled.Status, bundled.ContentType, bundled.Body) : null;
        }

        await _resourceGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string current = request.Url;
            string method = request.Method;
            byte[]? body = request.Body;
            bool sendCookies = request.SendCookies;
            string? contentType = request.ContentType;
            for (int redirect = 0; redirect <= MaximumResourceRedirects; redirect++)
            {
                if (!Uri.TryCreate(current, UriKind.Absolute, out Uri? uri) || !WebProtocolPage.IsWebAddress(current) || _rules.IsBlocked(uri.AbsoluteUri, out _))
                {
                    return null;
                }

                HazeGateResponse response;
                try
                {
                    using var message = HazeGateClient.CreateRequest(_address, _token, new HazeGateRequest("resource", uri.AbsoluteUri)
                    {
                        Method = method,
                        Body = body,
                        ContentType = contentType,
                        Headers = request.Headers?.Where(header => HtmlRendererResources.IsAllowedRequestHeader(header.Key, header.Value)).ToList(),
                        Cookie = sendCookies && Cookies.GetCookieHeader(uri) is { Length: > 0 } cookie ? cookie : null,
                        Referrer = request.Referrer,
                        Accept = HtmlRendererResources.GetAcceptHeader(request.Kind),
                        MaximumBytes = request.MaximumBytes,
                    });
                    response = await HazeGateClient.SendAsync(message, cancellationToken).ConfigureAwait(false);
                }
                catch (HazeGateException)
                {
                    return null;
                }

                if (sendCookies)
                {
                    StoreCookies(uri, response.SetCookies);
                }

                if (response.Status is 301 or 302 or 303 or 307 or 308 && response.Location is string location)
                {
                    if (!Uri.TryCreate(uri, location, out Uri? next))
                    {
                        return null;
                    }

                    // Like browsers, never follow an https -> http redirect for a part of a page.
                    if (uri.Scheme == Uri.UriSchemeHttps && next.Scheme != Uri.UriSchemeHttps)
                    {
                        return null;
                    }

                    if (HtmlRendererResources.RedirectsToGet(response.Status, method))
                    {
                        method = "GET";
                        body = null;
                        contentType = null;
                    }

                    sendCookies &= Uri.Compare(uri, next, UriComponents.SchemeAndServer, UriFormat.SafeUnescaped, StringComparison.OrdinalIgnoreCase) == 0;
                    current = next.AbsoluteUri;
                    continue;
                }

                if (response.Body.Length > request.MaximumBytes)
                {
                    return null;
                }

                return new PageResource(uri.AbsoluteUri, response.Status, response.ContentType, response.Body)
                {
                    StatusText = response.StatusText,
                    Headers = request.Kind is PageResourceKind.Data or PageResourceKind.Frame ? response.Headers : Array.Empty<KeyValuePair<string, string>>(),
                };
            }

            return null;
        }
        finally
        {
            _resourceGate.Release();
        }
    }

    private void StoreCookies(Uri address, IReadOnlyList<string> setCookies)
    {
        foreach (string setCookie in setCookies)
        {
            try
            {
                Cookies.SetCookies(address, setCookie);
            }
            catch (CookieException)
            {
                // An invalid cookie is ignored, as browsers do.
            }
        }
    }
}
