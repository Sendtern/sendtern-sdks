# Sendtern for Rust

Send transactional email, check delivery status, and capture test messages in Email Playground. The SDK requires Rust 1.88 or later and uses the blocking reqwest client with rustls.

```sh
cargo add sendtern --git https://github.com/Sendtern/sendtern-sdks --tag v0.3.0
cargo add serde_json
```

Set `SENDTERN_API_KEY` in your server environment. A sending-only key can send emails and create captures. Retrieving delivery status requires a full-access key.

```rust
use sendtern::Client;
use serde_json::json;

fn main() -> Result<(), Box<dyn std::error::Error>> {
    let client = Client::new(std::env::var("SENDTERN_API_KEY")?)?;
    let message = json!({
        "from": "sandbox@sendtern.test",
        "to": "recipient@example.test",
        "subject": "Your receipt",
        "text": "We received your payment."
    });
    let capture = client.capture(&message, Some("receipt-1042-preview"))?;
    println!("Email Playground capture {}", capture.id);
    Ok(())
}
```

Use `send(&message, key)` to submit a message for delivery. Set `from` to an address on a Sendtern-verified domain. Call `get_email(&id)` for typed delivery status and events, or `get(&id)` for the JSON object.

Use `send_batch(&messages, key)` to submit up to 100 messages. A validation error rejects the strict batch. Use `send_batch_permissive` to accept valid messages and report validation errors by their zero-based input index. Keep the same mode, payload, and idempotency key when retrying a batch. Pass `None` to omit the header.

Match on `sendtern::Error::Api` to inspect HTTP status, API error code, and the original `Retry-After` header when available. Use `Client::with_base_url` for a test environment. The client uses a 10-second network I/O timeout. In async applications, construct, use, and drop this client on a blocking thread, such as inside Tokio's `spawn_blocking`.

[Sendtern SDK guide](https://sendtern.com/docs/sdks) · [API reference](https://sendtern.com/docs/api-introduction)
