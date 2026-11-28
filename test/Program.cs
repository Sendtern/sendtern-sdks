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
try
{
    await client.SendAsync(mail with { subject = "changed" }, key);
    throw new Exception("expected an idempotency conflict");
}
catch (SendternException error)
{
    Check(error.Status == 409 && !string.IsNullOrEmpty(error.Code));
}
