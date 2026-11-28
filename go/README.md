# Sendtern for Go

Send transactional email, check delivery status, and capture test messages in Email Playground. The SDK requires Go 1.21 or later and uses the Go standard library.

```sh
go get github.com/Sendtern/sendtern-sdks/go@v0.2.0
```

Set `SENDTERN_API_KEY` in your server environment. A sending-only key can send emails and create captures. Retrieving delivery status requires a full-access key.

```go
package main

import (
    "context"
    "fmt"
    "log"
    "os"

    "github.com/Sendtern/sendtern-sdks/go"
)

func main() {
    client, err := sendtern.New(os.Getenv("SENDTERN_API_KEY"), "")
    if err != nil {
        log.Fatal(err)
    }
    message := map[string]string{
        "from":    "sandbox@sendtern.test",
        "to":      "recipient@example.test",
        "subject": "Your receipt",
        "text":    "We received your payment.",
    }
    capture, err := client.Capture(context.Background(), message, "receipt-1042-preview")
    if err != nil {
        log.Fatal(err)
    }
    fmt.Printf("Email Playground capture %s\n", capture.ID)
}
```

Use `Send(ctx, message, key)` to submit a message for delivery. Set `from` to an address on a Sendtern-verified domain. Call `GetEmail(ctx, id)` for typed delivery status and events, or `Get(ctx, id)` for the JSON object.

Use `SendBatch(ctx, messages, key)` to submit up to 100 messages as an array. A validation error rejects the strict batch. Use `SendBatchPermissive` to accept valid messages and report validation errors by their zero-based input index. Keep the same mode, payload, and idempotency key when retrying a batch. An empty key omits the header.

Use `errors.As(err, &apiError)` with `var apiError *sendtern.APIError` to inspect HTTP status, API error code, and the original `Retry-After` header when available. Each HTTP request has a 10-second timeout. Pass a context with a shorter deadline to cancel earlier. Pass a custom base URL as the second argument to `New` for a test environment.

[Sendtern SDK guide](https://sendtern.com/docs/sdks) · [API reference](https://sendtern.com/docs/api-introduction)
