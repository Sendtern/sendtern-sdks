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

    private async Task<T> RequestAsync<T>(HttpMethod method, string path, object? payload, string? idempotencyKey,
        bool permissive, Func<JsonElement, T> decode, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, endpoint + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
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
        using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
        {
            using var result = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (result.RootElement.ValueKind != JsonValueKind.Object)
                throw new JsonException("Sendtern returned an invalid JSON response. Expected an object.");
            return decode(result.RootElement);
        }

        string? code = null;
        string? message = null;
        try
        {
            using var failure = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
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
