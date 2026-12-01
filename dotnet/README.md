# Sendtern for .NET

Requires .NET 8 or later. Run these commands from your application directory.

```sh
curl -fLO https://github.com/Sendtern/sendtern-sdks/releases/download/v0.3.0/Sendtern.0.3.0.nupkg
dotnet add package Sendtern --version 0.3.0 --source .
```

Set the SENDTERN_API_KEY environment variable. Use a sender on a verified domain for live delivery.

```cs
using Sendtern;

var client = new SendternClient(Environment.GetEnvironmentVariable("SENDTERN_API_KEY")
    ?? throw new InvalidOperationException("Set SENDTERN_API_KEY"));
var message = new
{
    From = "Acme <hello@mail.example.com>",
    To = "you@example.com",
    Subject = "Welcome",
    Text = "Thanks for signing up."
};
var result = await client.SendAsync(message, idempotencyKey: "welcome-account-123");
Console.WriteLine(result.Id);
```

## Email operations

| Method | Result |
| --- | --- |
| SendAsync | Queues an email and returns its ID |
| SendBatchAsync | Queues up to 100 emails and returns their IDs in Data |
| SendBatchPermissiveAsync | Returns accepted IDs in Data and skipped rows in Errors, with zero-based indexes |
| GetAsync | Returns the email details and delivery events as a JsonElement |
| CaptureAsync | Captures an email in Email Playground without sending it |

Object properties are serialized as snake_case. Dictionary keys are sent as written, so use API field names such as reply_to. Use a full-access API key for GetAsync. To target a self-hosted installation, pass its base URL to the constructor.

In strict batches, a failing row rolls back the batch. Permissive batches skip rows that fail validation and require at least one valid row. Batches exclude attachments and scheduling.

If you retry after a timeout or another uncertain result, send the same payload and idempotency key. A nonempty key must contain 1–256 printable ASCII characters with no leading or trailing spaces. Omit the argument when you do not need an idempotency key.

API errors throw SendternException, which exposes Status, Code, and RetryAfter. Transport failures throw HttpRequestException, and invalid success responses throw JsonException. Each operation accepts a CancellationToken. The HTTP exchange has a ten-second timeout, including response download.

[SDK guide](https://sendtern.com/docs/sdks) · [API reference](https://sendtern.com/docs/api-introduction)

## Build and test

Run from the .NET package directory.

~~~sh
dotnet pack --configuration Release --output bin/packages
dotnet restore tests/ContractTests.csproj --source bin/packages
dotnet run --project tests/ContractTests.csproj --no-restore
~~~
