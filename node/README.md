# Sendtern for Node.js and TypeScript

Requires Node.js 18+. Supports ES modules and CommonJS.

```sh
npm install https://github.com/Sendtern/sendtern-sdks/releases/download/v0.3.0/sendtern-sdk-0.3.0.tgz
```

```js
import { Sendtern } from '@sendtern/sdk';

const apiKey = process.env.SENDTERN_API_KEY;
if (!apiKey) throw new Error('Set SENDTERN_API_KEY');
const client = new Sendtern(apiKey);
const message = {
  from: 'Acme <hello@mail.example.com>',
  to: 'you@example.com',
  subject: 'Welcome',
  text: 'Thanks for signing up.',
};
const { id } = await client.emails.send(message, { idempotencyKey: 'welcome-order-123' });
console.log(id);
```

Create a sending-only API key and replace the sender with an address on your
verified domain. Use a full-access key to call `client.emails.get(id)`. The
returned email includes `last_event` and the `events` timeline.

- `client.emails.sendBatch(messages, options)` queues up to 100 messages. Strict
  validation is the default. Set `batchValidation: 'permissive'` to accept valid
  messages and receive an optional `errors` array with the zero-based `index`
  and `message` for each skipped row.
- `client.emails.capture(message, options)` renders a complete message in Email
  Playground without delivering it. Include `from`, `to`, `subject`, and
  `text` or `html`. You can include safe custom headers and inline base64
  attachments.
- `new Sendtern(apiKey, { baseUrl, timeoutMs })` configures an alternate API
  endpoint and request timeout. The default timeout is 10 seconds. Use HTTPS
  when connecting to a remote endpoint.

An unsuccessful HTTP response raises `SendternError`. Read its `status`,
`code`, `retryAfter`, and `body` to handle it. If you retry a send or batch
after a timeout or other transient failure, reuse the same idempotency key and
payload. Honor any `Retry-After` header before retrying.

See the [Sendtern SDK documentation](https://sendtern.com/docs/sdks).
