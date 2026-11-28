using System.Net;
using System.Text.Json;
using Sendtern;

var builder = WebApplication.CreateSlimBuilder(args);
builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
await using var app = builder.Build();
var redirectRequests = 0;
var stalledHeadersSent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
app.MapGet("/prefix/emails/email-id", () => Results.Json(new { id = "email-id", subject = "Welcome", events = Array.Empty<object>() }));
app.MapPost("/prefix/emails/{**suffix}", async (HttpContext context) =>
{
    var request = context.Request;
    Check(request.Headers.Authorization == "Bearer st_local", "Missing bearer token");
    Check(request.Headers.Accept == "application/json", "Missing Accept header");
    Check(request.Headers.Cookie.Count == 0, "Cookies must stay disabled");
    Check(request.HasJsonContentType(), "Missing Content-Type header");
    using var input = await JsonDocument.ParseAsync(request.Body);
    var response = context.Response;
    switch (request.Headers["Idempotency-Key"].ToString())
    {
        case "ordered-batch":
            Check(request.Path == "/prefix/emails/batch", "Wrong batch path");
            Check(request.Headers["X-Batch-Validation"] == "permissive", "Missing batch validation header");
            Check(input.RootElement[1].GetProperty("subject").GetString() == "Welcome 🌍", "Expected a UTF-8 batch array");
            await response.WriteAsync("""{"data":[{"id":"email-id"}],"errors":[{"index":0,"message":"Invalid sender"}]}""");
            break;
        case "malformed-id":
            await response.WriteAsync("""{"id":123}""");
            break;
        case "malformed-batch":
            await response.WriteAsync("""{"data":[null]}""");
            break;
        case "malformed-error":
            response.StatusCode = 429;
            response.Headers.RetryAfter = "17";
            response.ContentType = "text/html; charset=bogus";
            await response.WriteAsync("<html>Rate limited</html>");
            break;
        case "oversized":
            await response.WriteAsync(new string(' ', 4 * 1024 * 1024 + 1));
            break;
        case "redirect":
            response.StatusCode = 307;
            response.Headers.Location = "/redirected";
            break;
        case "stalled":
            await response.WriteAsync("{");
            await response.Body.FlushAsync();
            stalledHeadersSent.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, context.RequestAborted);
            break;
        default:
            Check(!request.Headers.ContainsKey("Idempotency-Key"), "Expected an omitted idempotency key");
            Check(input.RootElement.GetProperty("subject").GetString() == "Welcome 🌍", "Expected a UTF-8 email");
            Check(input.RootElement.TryGetProperty("reply_to", out _), "Expected snake_case property names");
            response.Headers.SetCookie = "test=secret";
            await response.WriteAsync("""{"id":"email-id"}""");
            break;
    }
});
app.MapPost("/redirected", () =>
{
    Interlocked.Increment(ref redirectRequests);
    return Results.Ok();
});

await app.StartAsync();
try
{
    var client = new SendternClient(" st_local ", app.Urls.Single() + "/prefix/");
    var message = new { Subject = "Welcome 🌍", ReplyTo = "sender@example.test" };
    Check((await client.SendAsync(message)).Id == "email-id", "Expected an email ID");
    Check((await client.SendAsync(message, "")).Id == "email-id", "Empty idempotency keys must be omitted");
    Check((await client.GetAsync("email-id")).GetProperty("subject").GetString() == "Welcome", "Expected email detail");

    var batch = await client.SendBatchPermissiveAsync(new[] { message, message }, "ordered-batch");
    Check(batch.Data.Single() == new EmailId("email-id"), "Expected the accepted row");
    Check(batch.Errors.Single() == new BatchError(0, "Invalid sender"), "Expected the skipped row");

    await Expect<ArgumentException>(() => client.SendAsync(message, "unsafe\r\nheader"));
    await Expect<JsonException>(() => client.SendAsync(message, "malformed-id"));
    await Expect<JsonException>(() => client.SendBatchAsync(new[] { message }, "malformed-batch"));
    var limited = await Expect<SendternException>(() => client.SendAsync(message, "malformed-error"));
    Check(limited.Status == 429 && limited.Code is null && limited.RetryAfter == "17",
        "Expected the HTTP status and Retry-After on a non-JSON response");
    await Expect<HttpRequestException>(() => client.SendAsync(message, "oversized"));
    var redirect = await Expect<SendternException>(() => client.SendAsync(message, "redirect"));
    Check(redirect.Status == 307 && redirectRequests == 0, "Redirects must stay disabled");
    using var cancel = new CancellationTokenSource();
    var stalled = client.SendAsync(message, "stalled", cancel.Token);
    await stalledHeadersSent.Task.WaitAsync(TimeSpan.FromSeconds(5));
    cancel.Cancel();
    await Expect<OperationCanceledException>(() => stalled);
}
finally
{
    await app.StopAsync();
}

static void Check(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

static async Task<T> Expect<T>(Func<Task> call) where T : Exception
{
    try
    {
        await call();
    }
    catch (T error)
    {
        return error;
    }
    throw new InvalidOperationException($"Expected {typeof(T).Name}");
}
