# Sendtern SDKs

Use Sendtern from Node.js and TypeScript, Python, Ruby, PHP, Laravel, Go, Rust, Java, or .NET. Every SDK can send email, submit batches, list messages, look up delivery by ID, and capture test email in Email Playground.

[SDK guide](https://sendtern.com/docs/sdks) · [API reference](https://sendtern.com/docs/api-introduction) · [Release v0.3.0](https://github.com/Sendtern/sendtern-sdks/releases/tag/v0.3.0)

## Install

| SDK | Requirements | Distribution | Installation and examples |
| --- | --- | --- | --- |
| Node.js and TypeScript | Node.js 18+ | [GitHub release](https://github.com/Sendtern/sendtern-sdks/releases/tag/v0.3.0) | [Node.js](node/README.md) |
| Python | Python 3.9+ | [GitHub release](https://github.com/Sendtern/sendtern-sdks/releases/tag/v0.3.0) | [Python](python/README.md) |
| Ruby | Ruby 3.1+ | [GitHub release](https://github.com/Sendtern/sendtern-sdks/releases/tag/v0.3.0) | [Ruby](ruby/README.md) |
| PHP | PHP 8.1+, cURL and Composer | [Packagist](https://packagist.org/packages/sendtern/sdk) | [PHP](php/README.md) |
| Laravel | Laravel 12+ | [Packagist](https://packagist.org/packages/sendtern/sdk) | [Laravel](php/README.md#laravel) |
| Go | Go 1.21+ | [pkg.go.dev](https://pkg.go.dev/github.com/Sendtern/sendtern-sdks/go@v0.3.1) | [Go](go/README.md) |
| Rust | Rust 1.88+ | [GitHub source](https://github.com/Sendtern/sendtern-sdks/tree/v0.3.0/rust) | [Rust](rust/README.md) |
| Java | Java 17+ | [GitHub release](https://github.com/Sendtern/sendtern-sdks/releases/tag/v0.3.0) | [Java](java/README.md) |
| .NET | .NET 8+ | [GitHub release](https://github.com/Sendtern/sendtern-sdks/releases/tag/v0.3.0) | [.NET](dotnet/README.md) |

For PHP and Laravel, run `composer require sendtern/sdk`. For Go, run `go get github.com/Sendtern/sendtern-sdks/go@v0.3.1`. The GitHub release includes the downloadable artifacts and SHA-256 checksums.

## Make your first API call

Create a [sending-only API key](https://sendtern.com/dashboard/api-keys) and set `SENDTERN_API_KEY` in your server environment. Start in Email Playground, where you can inspect the captured message without delivering it.

```sh
npm install https://github.com/Sendtern/sendtern-sdks/releases/download/v0.3.0/sendtern-sdk-0.3.0.tgz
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
| List | `GET /emails` | Searchable email summaries with `after` pagination |
| Capture | `POST /test/emails` | ID in Email Playground |

- **Keys.** A sending-only key can send and capture. Listing email and reading delivery details require a full-access key for the client project. Keep both keys on the server and out of source control.
- **Delivery.** A successful send means Sendtern accepted the request for processing. Use `last_event` or the email timeline in the dashboard to follow delivery.
- **Batches.** The default strict mode rejects the entire batch if validation fails. Permissive mode can accept valid rows and returns indexed errors for rejected rows. An entirely invalid batch returns an API error.
- **Retries.** Reuse the same idempotency key, payload, and batch mode when retrying an operation. The send and batch endpoints retain replay results for 24 hours. Honor `Retry-After` when provided.
- **Base URL.** Clients default to `https://sendtern.com`. For a self-hosted instance, configure its native API base URL through the client constructor.

## Use other client endpoints

Use the JSON method for routes in the [client OpenAPI specification](https://sendtern.com/openapi.json). Pass a path such as `/domains` or `/emails?limit=20`. Encode each user-supplied path segment or query value before building the path. An HTTP 204 response returns the language's null value or no result in Go.

| SDK | List emails | JSON request | Binary download |
| --- | --- | --- | --- |
| Node.js / TypeScript | `client.emails.list({ limit: 20 })` | `client.request('GET', '/domains')` | `client.download(path)` |
| Python | `client.emails.list(limit=20)` | [GitHub release](https://github.com/Sendtern/sendtern-sdks/releases/tag/v0.3.0) | `client.request('GET', '/domains')` | `client.download(path)` |
| Ruby | `client.emails.list(limit: 20)` | [GitHub release](https://github.com/Sendtern/sendtern-sdks/releases/tag/v0.3.0) | `client.request('GET', '/domains')` | `client.download(path)` |
| PHP / Laravel | `$client->list(limit: 20)` | `$client->request('GET', '/domains')` | `$client->download($path)` |
| Go | `client.List(ctx, sendtern.ListOptions{Limit: 20})` | [pkg.go.dev](https://pkg.go.dev/github.com/Sendtern/sendtern-sdks/go@v0.3.1) | `client.Request(ctx, http.MethodGet, "/domains", nil, "", &result)` | `client.Download(ctx, path)` |
| Rust | `client.list(&ListOptions { limit: Some(20), ..Default::default() })` | [GitHub source](https://github.com/Sendtern/sendtern-sdks/tree/v0.3.0/rust) | `client.request(ApiMethod::Get, "/domains", None, None)` | `client.download(path)` |
| Java | `client.list(20, null, null, null)` | [GitHub release](https://github.com/Sendtern/sendtern-sdks/releases/tag/v0.3.0) | `client.request("GET", "/domains", null, null)` | `client.download(path)` |
| .NET | `client.ListAsync(limit: 20)` | [GitHub release](https://github.com/Sendtern/sendtern-sdks/releases/tag/v0.3.0) | `client.RequestAsync(HttpMethod.Get, "/domains")` | `client.DownloadAsync(path)` |

When `has_more` is true, pass the last message ID as `after` and keep the same filters. The download methods return the original bytes of binary endpoints listed in your deployment's OpenAPI specification. Check that specification for route availability and required key permissions.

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
