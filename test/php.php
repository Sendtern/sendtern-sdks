<?php
declare(strict_types=1);

require __DIR__ . '/vendor/autoload.php';

use Sendtern\ApiException;
use Sendtern\Client;

function verify(bool $condition): void {
    if (!$condition) {
        throw new RuntimeException('Sendtern smoke test failed');
    }
}

$stack = $argv[1] ?? 'php';
if ($stack === 'laravel') {
    $app = new Illuminate\Foundation\Application(__DIR__);
    $app->instance('config', new Illuminate\Config\Repository([
        'services' => ['sendtern' => ['key' => getenv('SENDTERN_API_KEY'), 'base_url' => getenv('SENDTERN_BASE_URL')]],
    ]));
    $app->register(Sendtern\Laravel\SendternServiceProvider::class);
    $client = $app->make(Client::class);
    verify($client === $app->make(Client::class));
} else {
    $client = new Client(getenv('SENDTERN_API_KEY'), getenv('SENDTERN_BASE_URL'));
}

$mail = ['from' => 'sandbox@sendtern.test', 'to' => 'demo@example.test', 'subject' => $stack, 'text' => 'Hello, 🌍'];
$key = "sdk-$stack-send";
$first = $client->send($mail, $key);
verify(!empty($first['id']));
verify($client->send($mail, $key) === $first);
$lookup = $client->get($first['id']);
verify($lookup['subject'] === $mail['subject'] && $lookup['last_event'] === 'queued');
verify(count($client->sendBatch([$mail, $mail], "sdk-$stack-batch")['data']) === 2);
$mixed = [$mail, array_replace($mail, ['to' => 'invalid'])];
try {
    $client->sendBatch($mixed, "sdk-$stack-strict");
    throw new RuntimeException('strict batch accepted an invalid row');
} catch (ApiException $error) {
    verify($error->status === 422);
}
$partial = $client->sendBatchPermissive($mixed, "sdk-$stack-permissive");
verify(count($partial['data']) === 1 && array_column($partial['errors'], 'index') === [1]);
verify($client->sendBatchPermissive($mixed, "sdk-$stack-permissive") === $partial);
verify(!empty($client->capture($mail, "sdk-$stack-capture")['id']));
try {
    $client->send(array_replace($mail, ['subject' => 'changed']), $key);
    throw new RuntimeException('expected an idempotency conflict');
} catch (ApiException $error) {
    verify($error->status === 409 && !empty($error->errorCode));
}

if (($fixture = getenv('SENDTERN_SDK_TRANSPORT_FIXTURE')) !== false) {
    foreach (['rate' => 429, 'redirect' => 307] as $scenario => $status) {
        $transport = new Client(getenv('SENDTERN_API_KEY'), "$fixture/$scenario");
        try {
            $transport->send($mail);
            throw new RuntimeException("expected HTTP $status");
        } catch (ApiException $error) {
            verify($error->status === $status);
            if ($status === 429) {
                verify($error->errorCode === 'rate_limit' && $error->retryAfter === '3');
            }
        }
    }
    try {
        (new Client(getenv('SENDTERN_API_KEY'), "$fixture/invalid"))->send($mail);
        throw new RuntimeException('accepted a malformed success response');
    } catch (UnexpectedValueException $error) {
        verify(str_contains($error->getMessage(), 'email ID'));
    }
}

$page = $client->list(limit: 1, q: $stack);
verify($page['has_more'] && $page['data'][0]['subject'] === $stack);
if (($captureId = getenv('SENDTERN_SDK_CAPTURE_ID')) !== false) {
    $path = "/test/emails/$captureId";
    verify($client->request('GET', $path)['id'] === $captureId);
    verify($client->download($path . '/attachments/0') === pack('C*', 0, 255, 10, 13));
    $email = "$stack+blocked@example.test";
    verify($client->request('POST', '/suppressions', ['email' => $email])['email'] === $email);
    verify($client->request('DELETE', '/suppressions/' . rawurlencode($email)) === null);
    try {
        $client->download('/emails/%2e%2e/internal');
        throw new RuntimeException('accepted a path outside the native API');
    } catch (InvalidArgumentException) {
        // Expected: API credentials stay within the native routes.
    }
}
