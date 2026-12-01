using Sendtern;

static void Check(bool condition)
{
    if (!condition) throw new Exception("Sendtern smoke test failed");
}

var client = new SendternClient(Environment.GetEnvironmentVariable("SENDTERN_API_KEY")!,
    Environment.GetEnvironmentVariable("SENDTERN_BASE_URL")!);
var mail = new { from = "sandbox@sendtern.test", to = "demo@example.test", subject = "dotnet", text = "Hello, 🌍" };
const string key = "sdk-dotnet-send";
var first = await client.SendAsync(mail, key);
Check(!string.IsNullOrEmpty(first.Id));
Check(await client.SendAsync(mail, key) == first);
var lookup = await client.GetAsync(first.Id);
Check(lookup.GetProperty("subject").GetString() == mail.subject && lookup.GetProperty("last_event").GetString() == "queued");
Check((await client.SendBatchAsync(new[] { mail, mail }, "sdk-dotnet-batch")).Data.Count == 2);
var mixed = new[] { mail, mail with { to = "invalid" } };
try
{
    await client.SendBatchAsync(mixed, "sdk-dotnet-strict");
    throw new Exception("strict batch accepted an invalid row");
}
catch (SendternException error)
{
    Check(error.Status == 422);
}
var partial = await client.SendBatchPermissiveAsync(mixed, "sdk-dotnet-permissive");
Check(partial.Data.Count == 1 && partial.Errors.Count == 1 && partial.Errors[0].Index == 1);
var replayed = await client.SendBatchPermissiveAsync(mixed, "sdk-dotnet-permissive");
Check(replayed.Data[0] == partial.Data[0]);
Check(!string.IsNullOrEmpty((await client.CaptureAsync(mail, "sdk-dotnet-capture")).Id));
var page = await client.ListAsync(limit: 1, query: "dotnet");
Check(page.GetProperty("has_more").GetBoolean());
Check(page.GetProperty("data")[0].GetProperty("subject").GetString() == "dotnet");
if (Environment.GetEnvironmentVariable("SENDTERN_SDK_CAPTURE_ID") is { } captureId)
{
    var path = "/test/emails/" + captureId;
    Check((await client.RequestAsync(HttpMethod.Get, path))?.GetProperty("id").GetString() == captureId);
    Check((await client.DownloadAsync(path + "/attachments/0")).SequenceEqual(new byte[]{0, 255, 10, 13}));
    var email = "dotnet+blocked@example.test";
    Check((await client.RequestAsync(HttpMethod.Post, "/suppressions", new { email }))?.GetProperty("email").GetString() == email);
    Check(await client.RequestAsync(HttpMethod.Delete, "/suppressions/" + Uri.EscapeDataString(email)) is null);
    try
    {
        await client.DownloadAsync("/emails/%2e%2e/internal");
        throw new Exception("accepted a path outside the native API");
    }
    catch (ArgumentException)
    {
        // Expected.
    }
}
try
{
    await client.SendAsync(mail with { subject = "changed" }, key);
    throw new Exception("expected an idempotency conflict");
}
catch (SendternException error)
{
    Check(error.Status == 409 && !string.IsNullOrEmpty(error.Code));
}
