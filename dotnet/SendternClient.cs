using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sendtern;

public sealed record EmailId(string Id);
public sealed record BatchResult(IReadOnlyList<EmailId> Data);
public sealed record BatchError(int Index, string Message);
public sealed record PermissiveBatchResult(IReadOnlyList<EmailId> Data, IReadOnlyList<BatchError> Errors);

public sealed class SendternException : Exception
{
    public int Status { get; }
    public string? Code { get; }
    public string? RetryAfter { get; }

    internal SendternException(int status, string? code, string message, string? retryAfter) : base(message)
    {
        Status = status;
        Code = code;
        RetryAfter = retryAfter;
    }
}

/// <summary>A thread-safe client for the native Sendtern email API.</summary>
public sealed class SendternClient
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    })
    {
        Timeout = TimeSpan.FromSeconds(10),
        MaxResponseContentBufferSize = 4 * 1024 * 1024
    };

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };
    private static readonly Regex BearerToken = new(@"\A[A-Za-z0-9._~+/-]+=*\z");
    private static readonly Regex EmailIdentifier = new(@"\A[A-Za-z0-9_-]+\z");
    private static readonly Regex IdempotencyKey = new(@"\A[!-~](?:[ -~]{0,254}[!-~])?\z");
    private static readonly Regex ApiPath = new(@"\A/(?:emails|test/emails|receiving/emails|templates|suppressions|domains|api-keys|events)(?:/|\z)");
    private static readonly Regex UnsafePath = new(@"//|(?:\A|/)\.{1,2}(?:/|\z)|%(?:2e|2f|5c)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex InvalidUri = new(@"[^!-~]|[#\\]|%(?![0-9a-f]{2})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private readonly string key;
    private readonly string endpoint;

    public SendternClient(string apiKey, string baseUrl = "https://sendtern.com")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        key = apiKey.Trim();
        if (!BearerToken.IsMatch(key))
            throw new ArgumentException("Invalid Sendtern API key", nameof(apiKey));

        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) || (uri.Scheme is not ("http" or "https"))
            || uri.Host.Length == 0 || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0
            || baseUrl.Any(char.IsControl) || baseUrl.Contains('\\'))
        {
            throw new ArgumentException("Invalid Sendtern base URL", nameof(baseUrl));
        }

        endpoint = uri.AbsoluteUri.TrimEnd('/');
    }

    public Task<EmailId> SendAsync(object message, string? idempotencyKey = null, CancellationToken cancellationToken = default) =>
        RequestAsync(HttpMethod.Post, "/emails", message ?? throw new ArgumentNullException(nameof(message)),
            idempotencyKey, false, ReadId, cancellationToken);

    public Task<BatchResult> SendBatchAsync(IEnumerable<object> messages, string? idempotencyKey = null, CancellationToken cancellationToken = default) =>
        RequestAsync(HttpMethod.Post, "/emails/batch", messages ?? throw new ArgumentNullException(nameof(messages)),
            idempotencyKey, false, result => new BatchResult(ReadBatchData(result)), cancellationToken);

    /// <summary>Queues valid rows and returns errors for skipped rows, indexed from zero.</summary>
    public Task<PermissiveBatchResult> SendBatchPermissiveAsync(IEnumerable<object> messages, string? idempotencyKey = null,
        CancellationToken cancellationToken = default) =>
        RequestAsync(HttpMethod.Post, "/emails/batch", messages ?? throw new ArgumentNullException(nameof(messages)),
            idempotencyKey, true, result => new PermissiveBatchResult(ReadBatchData(result), ReadBatchErrors(result)), cancellationToken);

    public Task<JsonElement> GetAsync(string id, CancellationToken cancellationToken = default)
    {
        if (id is null || !EmailIdentifier.IsMatch(id))
            throw new ArgumentException("Invalid email ID", nameof(id));

        return RequestAsync(HttpMethod.Get, "/emails/" + id, null, null, false, result =>
        {
            ReadId(result);
            return result.Clone();
        }, cancellationToken);
    }

    public Task<EmailId> CaptureAsync(object message, string? idempotencyKey = null, CancellationToken cancellationToken = default) =>
        RequestAsync(HttpMethod.Post, "/test/emails", message ?? throw new ArgumentNullException(nameof(message)),
            idempotencyKey, false, ReadId, cancellationToken);

    /// <summary>Calls a documented native JSON endpoint. HTTP 204 returns null.</summary>
    public async Task<JsonElement?> RequestAsync(HttpMethod method, string path, object? body = null,
        string? idempotencyKey = null, CancellationToken cancellationToken = default)
    {
        ValidatePath(path);
        bool writes = method == HttpMethod.Post || method == HttpMethod.Patch;
        if (!writes && method != HttpMethod.Get && method != HttpMethod.Delete)
            throw new ArgumentException("Unsupported Sendtern HTTP method", nameof(method));
        if (!writes && body is not null)
            throw new ArgumentException("A request body requires POST or PATCH", nameof(body));

        var (status, data) = await ExchangeAsync(method, path, writes ? body ?? new { } : null,
            idempotencyKey, false, "application/json", cancellationToken).ConfigureAwait(false);
        if (status == 204)
            return null;
        using var result = JsonDocument.Parse(data);
        return result.RootElement.Clone();
    }

    /// <summary>Downloads the original bytes of a documented native binary endpoint.</summary>
    public async Task<byte[]> DownloadAsync(string path, CancellationToken cancellationToken = default)
    {
        ValidatePath(path);
        var (_, data) = await ExchangeAsync(HttpMethod.Get, path, null, null, false,
            "application/octet-stream", cancellationToken).ConfigureAwait(false);
        return data;
    }

    /// <summary>Lists email summaries with optional filters and a full-access key.</summary>
    public Task<JsonElement> ListAsync(int? limit = null, string? after = null, string? query = null,
        string? status = null, CancellationToken cancellationToken = default)
    {
        var values = new Dictionary<string, string?>
        {
            ["limit"] = limit?.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["after"] = after, ["q"] = query, ["status"] = status
        };
        var encoded = string.Join("&", values.Where(pair => pair.Value is not null)
            .Select(pair => pair.Key + "=" + Uri.EscapeDataString(pair.Value!)));
        return RequestAsync(HttpMethod.Get, encoded.Length == 0 ? "/emails" : "/emails?" + encoded,
            null, null, false, result => result.Clone(), cancellationToken);
    }

    private static void ValidatePath(string path)
    {
        if (path is null || InvalidUri.IsMatch(path))
            throw new ArgumentException("Expected a native Sendtern API path with encoded query parameters", nameof(path));
        var pathname = path.Split('?', 2)[0];
        if (!ApiPath.IsMatch(pathname) || UnsafePath.IsMatch(pathname))
            throw new ArgumentException("Expected a native Sendtern API path", nameof(path));
    }

    private async Task<T> RequestAsync<T>(HttpMethod method, string path, object? payload, string? idempotencyKey,
        bool permissive, Func<JsonElement, T> decode, CancellationToken cancellationToken)
    {
        var (_, data) = await ExchangeAsync(method, path, payload, idempotencyKey, permissive,
            "application/json", cancellationToken).ConfigureAwait(false);
        using var result = JsonDocument.Parse(data);
        if (result.RootElement.ValueKind != JsonValueKind.Object)
            throw new JsonException("Sendtern returned an invalid JSON response. Expected an object.");
        return decode(result.RootElement);
    }

    private async Task<(int Status, byte[] Data)> ExchangeAsync(HttpMethod method, string path, object? payload,
        string? idempotencyKey, bool permissive, string accept, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, endpoint + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
        if (!string.IsNullOrEmpty(idempotencyKey))
        {
            if (!IdempotencyKey.IsMatch(idempotencyKey))
                throw new ArgumentException("Invalid Sendtern idempotency key", nameof(idempotencyKey));
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }
        if (permissive)
            request.Headers.Add("X-Batch-Validation", "permissive");
        if (payload is not null)
            request.Content = JsonContent.Create(payload, options: Json);

        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
        var data = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
            return ((int)response.StatusCode, data);

        string? code = null;
        string? message = null;
        try
        {
            using var failure = JsonDocument.Parse(data);
            code = StringProperty(failure.RootElement, "name");
            message = StringProperty(failure.RootElement, "message");
        }
        catch (JsonException)
        {
            // Intermediaries can return an HTML or empty error response.
        }
        var status = (int)response.StatusCode;
        var retryAfter = response.Headers.TryGetValues("Retry-After", out var values) ? values.FirstOrDefault() : null;
        throw new SendternException(status, code,
            string.IsNullOrWhiteSpace(message) ? $"Sendtern request failed (HTTP {status})" : message, retryAfter);
    }

    private static EmailId ReadId(JsonElement result)
    {
        var id = StringProperty(result, "id");
        if (id is null || !EmailIdentifier.IsMatch(id))
            throw new JsonException("Sendtern returned an invalid email ID.");
        return new EmailId(id);
    }

    private static IReadOnlyList<EmailId> ReadBatchData(JsonElement result)
    {
        if (!result.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array || data.GetArrayLength() == 0)
            throw new JsonException("Sendtern returned an invalid batch response. Expected at least one email ID.");
        return new List<EmailId>(data.EnumerateArray().Select(ReadId)).AsReadOnly();
    }

    private static IReadOnlyList<BatchError> ReadBatchErrors(JsonElement result)
    {
        if (!result.TryGetProperty("errors", out var errors))
            return Array.Empty<BatchError>();
        if (errors.ValueKind != JsonValueKind.Array)
            throw new JsonException("Sendtern returned an invalid batch response. Expected a list of row errors.");

        var rows = new List<BatchError>();
        foreach (var error in errors.EnumerateArray())
        {
            var message = StringProperty(error, "message");
            if (message is null || !error.TryGetProperty("index", out var index) ||
                index.ValueKind != JsonValueKind.Number || !index.TryGetInt32(out var row) || row < 0)
            {
                throw new JsonException("Sendtern returned an invalid batch response. Expected a row index and message.");
            }
            rows.Add(new BatchError(row, message));
        }
        return rows.AsReadOnly();
    }

    private static string? StringProperty(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
