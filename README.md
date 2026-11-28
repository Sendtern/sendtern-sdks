# Sendtern SDKs

Use Sendtern from Node.js and TypeScript, Python, Ruby, PHP, Laravel, Go, Rust, Java, or .NET. Every SDK can send email, submit batches, look up email by ID, and capture test email in Email Playground.

[SDK guide](https://sendtern.com/docs/sdks) · [API reference](https://sendtern.com/docs/api-introduction) · [Release v0.2.0](https://github.com/Sendtern/sendtern-sdks/releases/tag/v0.2.0)

## Install

| SDK | Requirements | Installation and examples |
| --- | --- | --- |
| Node.js and TypeScript | Node.js 18+ | [Node.js](node/README.md) |
| Python | Python 3.9+ | [Python](python/README.md) |
| Ruby | Ruby 3.1+ | [Ruby](ruby/README.md) |
| PHP | PHP 8.1+, cURL and Composer | [PHP](php/README.md) |
| Laravel | Laravel 12+ | [Laravel](php/README.md#laravel) |
| Go | Go 1.21+ | [Go](go/README.md) |
| Rust | Rust 1.88+ | [Rust](rust/README.md) |
| Java | Java 17+ | [Java](java/README.md) |
| .NET | .NET 8+ | [.NET](dotnet/README.md) |

The GitHub release hosts the npm archive, Python wheel, Ruby gem, Java JAR, NuGet package, and SHA-256 checksums. Composer and Cargo install from the release tag. Go installs from the module tag `go/v0.2.1`.

## Make your first API call

Create a [sending-only API key](https://sendtern.com/dashboard/api-keys) and set `SENDTERN_API_KEY` in your server environment. Start in Email Playground, where you can inspect the captured message without delivering it.

```sh
npm install https://github.com/Sendtern/sendtern-sdks/releases/download/v0.2.0/sendtern-sdk-0.2.0.tgz
```

Save this as `sendtern-example.mjs` and run `node sendtern-example.mjs`.

```js
import { Sendtern } from '@sendtern/sdk';

const sendtern = new Sendtern(process.env.SENDTERN_API_KEY);
const { id } = await sendtern.emails.capture({
  from: 'sandbox@sendtern.test',
  to: 'you@example.com',
  subject: 'Sendtern integration check',
  text: 'This message was captured by Sendtern.',
});
console.log(id);
```

The ID appears in [Email Playground](https://sendtern.com/dashboard/playground). When you are ready to send a live message, verify your sending domain, use a sender address on that domain, and call the SDK send method.

## API behavior

| Operation | HTTP endpoint | Result |
| --- | --- | --- |
| Send | `POST /emails` | ID of the accepted email |
| Send batch | `POST /emails/batch` | IDs of the accepted emails and, in permissive mode, errors with their original indexes |
| Look up | `GET /emails/{id}` | Delivery state in `last_event` and an `events` timeline |
| Capture | `POST /test/emails` | ID in Email Playground |

- **Keys.** A sending-only key can send and capture. Email lookup requires a full-access key. Keep both keys on the server and out of source control.
- **Delivery.** A successful send means Sendtern accepted the request for processing. Use `last_event` or the email timeline in the dashboard to follow delivery.
- **Batches.** The default strict mode rejects the entire batch if validation fails. Permissive mode can accept valid rows and returns indexed errors for rejected rows. An entirely invalid batch returns an API error.
- **Retries.** Reuse the same idempotency key, payload, and batch mode when retrying an operation. The send and batch endpoints retain replay results for 24 hours. Honor `Retry-After` when provided.
- **Base URL.** Clients default to `https://sendtern.com`. For a self-hosted instance, configure its native API base URL through the client constructor.

## Verify a release

Use the checksum file attached to the release to verify the downloads.

```sh
sha256sum -c SHA256SUMS
```

To build the release locally, install the toolchains listed above plus uv and Maven. Run the build script from the repository root.

```sh
bash test/build.sh ./artifacts
```

The installation smoke tests exercise all nine integrations against an isolated Sendtern sandbox. Set `SENDTERN_BASE_URL` and a full-access `SENDTERN_API_KEY` for that sandbox.

```sh
bash test/run.sh
# To test packages built locally
bash test/run.sh /path/to/artifacts
```

The SDKs are available under the [MIT License](LICENSE).
