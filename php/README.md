# Sendtern for PHP and Laravel

Requires PHP 8.1 or later, the cURL extension, and Composer. The official SDK is available on [Packagist](https://packagist.org/packages/sendtern/sdk).

```sh
composer require sendtern/sdk
```

Set `SENDTERN_API_KEY` in your server environment. Save the example beside
`composer.json` as `sendtern-example.php` and run `php sendtern-example.php`.

```php
<?php
require __DIR__ . '/vendor/autoload.php';

$client = new Sendtern\Client(getenv('SENDTERN_API_KEY'));
$result = $client->capture([
    'from' => 'sandbox@sendtern.test',
    'to' => 'you@example.com',
    'subject' => 'Sendtern integration check',
    'text' => 'This message was captured by Sendtern.',
]);
echo $result['id'] . PHP_EOL;
```

Open [Email Playground](https://sendtern.com/dashboard/playground) and find the
printed ID. To send a live email, call `$client->send($message, $idempotencyKey)`
with a sender on a verified domain. Use `sendBatch()` for strict batches or
`sendBatchPermissive()` to receive accepted IDs along with validation errors
indexed by their original position. Use a full-access key with `get()` to read
the email's `last_event`.

HTTP errors throw `Sendtern\ApiException`. Its `status`, `errorCode`, and
`retryAfter` properties expose the HTTP status, API error name, and retry hint.

## Laravel

In Laravel 12 or later, the Composer package registers `Sendtern\Client` in
the service container through package discovery. Add the following entry
to the array in `config/services.php`.

```php
'sendtern' => [
    'key' => env('SENDTERN_API_KEY'),
    'base_url' => env('SENDTERN_BASE_URL', 'https://sendtern.com'),
],
```

Inject `Sendtern\Client` into your command or job. In an Artisan closure,
resolve it with `app(\Sendtern\Client::class)`. Rebuild Laravel's configuration
cache after changing these settings.

For the complete Artisan example, open the [integration assistant](https://sendtern.com/dashboard/integration)
and choose Laravel.
