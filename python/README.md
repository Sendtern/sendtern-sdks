# Sendtern for Python

Requires Python 3.9+. The synchronous client uses the standard library and
includes type hints.

```sh
python -m pip install https://github.com/Sendtern/sendtern-sdks/releases/download/v0.2.0/sendtern-0.2.0-py3-none-any.whl
```

```python
import os
from sendtern import Sendtern

client = Sendtern(os.environ["SENDTERN_API_KEY"])
message = {
    "from": "Acme <hello@mail.example.com>",
    "to": "you@example.com",
    "subject": "Welcome",
    "text": "Thanks for signing up.",
}
result = client.emails.send(message, idempotency_key="welcome-order-123")
print(result["id"])
```

Create a sending-only API key and replace the sender with an address on your
verified domain. Use a full-access key to call `client.emails.get(email_id)`.
The returned email includes `last_event` and the `events` timeline.

- `client.emails.send_batch(messages, idempotency_key=key)` queues up to 100
  messages. Strict validation is the default. Pass
  `batch_validation="permissive"` to accept valid messages and receive an
  optional `errors` list with the zero-based `index` and `message` for each
  skipped row.
- `client.emails.capture(message, idempotency_key=key)` renders a complete
  message in Email Playground without delivering it. Include `from`, `to`,
  `subject`, and `text` or `html`. You can include safe custom headers and
  inline base64 attachments.
- `Sendtern(api_key, base_url=..., timeout=...)` configures an alternate API
  endpoint and socket timeout in seconds. The default timeout is 10 seconds.
  Use HTTPS when connecting to a remote endpoint.

An unsuccessful HTTP response raises `SendternError`. Read its `status`,
`code`, `retry_after`, and `body` to handle it. If you retry a send or batch
after a timeout or other transient failure, reuse the same idempotency key and
payload. Honor any `Retry-After` header before retrying.

See the [Sendtern SDK documentation](https://sendtern.com/docs/sdks).
