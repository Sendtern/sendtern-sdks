<?php
declare(strict_types=1);

namespace Sendtern;

final class Client
{
    private const MAX_RESPONSE_BYTES = 8 * 1024 * 1024;

    private readonly string $key;
    private readonly string $baseUrl;

    public function __construct(string $apiKey, string $baseUrl = 'https://sendtern.com', private readonly int $timeout = 10)
    {
        $this->key = trim($apiKey);
        if (!preg_match('/\A[\x21-\x7E]+\z/', $this->key)) {
            throw new \InvalidArgumentException('A valid Sendtern API key is required');
        }
        if ($timeout < 1) {
            throw new \InvalidArgumentException('The timeout must be at least one second');
        }
        $url = parse_url($baseUrl);
        if (!$url || !in_array(strtolower($url['scheme'] ?? ''), ['https', 'http'], true) || empty($url['host']) ||
            isset($url['user']) || isset($url['pass']) || isset($url['query']) || isset($url['fragment']) ||
            preg_match('/[\x00-\x20\x7F\\\\]/', $baseUrl)) {
            throw new \InvalidArgumentException('Invalid Sendtern base URL');
        }
        $this->baseUrl = rtrim($baseUrl, '/');
    }

    /** @param array<string, mixed> $message
     *  @return array{id: string}
     */
    public function send(array $message, ?string $idempotencyKey = null): array
    {
        return $this->emailId($this->exchange('POST', '/emails', $message, $idempotencyKey));
    }

    /** @param list<array<string, mixed>> $messages
     *  @return array{data: list<array{id: string}>}
     */
    public function sendBatch(array $messages, ?string $idempotencyKey = null): array
    {
        return $this->batch($messages, $idempotencyKey, false);
    }

    /** @param list<array<string, mixed>> $messages
     *  @return array{data: list<array{id: string}>, errors?: list<array{index: int, message: string}>}
     */
    public function sendBatchPermissive(array $messages, ?string $idempotencyKey = null): array
    {
        return $this->batch($messages, $idempotencyKey, true);
    }

    /** @return array<string, mixed> */
    public function get(string $id): array
    {
        if (!preg_match('/\A[A-Za-z0-9_-]+\z/', $id)) {
            throw new \InvalidArgumentException('Invalid email ID');
        }
        $email = $this->emailId($this->exchange('GET', '/emails/' . $id));
        if (!is_string($email['last_event'] ?? null)) {
            throw new \UnexpectedValueException('Sendtern response is missing the last email event');
        }
        return $email;
    }

    /** @param array<string, mixed> $message
     *  @return array{id: string}
     */
    public function capture(array $message, ?string $idempotencyKey = null): array
    {
        return $this->emailId($this->exchange('POST', '/test/emails', $message, $idempotencyKey));
    }

    /** @return array{object: string, data: list<array<string, mixed>>, has_more: bool} */
    public function list(?int $limit = null, ?string $after = null, ?string $q = null, ?string $status = null): array
    {
        $query = http_build_query(compact('limit', 'after', 'q', 'status'), '', '&', PHP_QUERY_RFC3986);
        return $this->exchange('GET', '/emails' . ($query === '' ? '' : '?' . $query));
    }

    /** Call a native JSON endpoint. HTTP 204 returns null. */
    public function request(string $method, string $path, ?array $body = null, ?string $idempotencyKey = null): ?array
    {
        NativePath::validate($path);
        if (!in_array($method, ['GET', 'POST', 'PATCH', 'DELETE'], true)) {
            throw new \InvalidArgumentException('Unsupported Sendtern HTTP method');
        }
        $writes = $method === 'POST' || $method === 'PATCH';
        if (!$writes && $body !== null) {
            throw new \InvalidArgumentException('A request body requires POST or PATCH');
        }
        return $this->exchange($method, $path, $writes ? ($body ?? new \stdClass()) : null, $idempotencyKey, native: true);
    }

    /** Download the original bytes of a native binary endpoint. */
    public function download(string $path): string
    {
        NativePath::validate($path);
        return $this->exchange('GET', $path, binary: true);
    }

    private function emailId(array $result): array
    {
        if (!is_string($result['id'] ?? null) || trim($result['id']) === '') {
            throw new \UnexpectedValueException('Sendtern response is missing the email ID');
        }
        return $result;
    }

    private function batch(array $messages, ?string $idempotencyKey, bool $permissive): array
    {
        if (!array_is_list($messages)) {
            throw new \InvalidArgumentException('A batch must be a list of messages');
        }
        $result = $this->exchange('POST', '/emails/batch', $messages, $idempotencyKey, $permissive);
        if (!is_array($result['data'] ?? null) || !array_is_list($result['data'])) {
            throw new \UnexpectedValueException('Sendtern response is missing the batch data');
        }
        foreach ($result['data'] as $email) {
            if (!is_array($email)) {
                throw new \UnexpectedValueException('Sendtern response contains an invalid batch item');
            }
            $this->emailId($email);
        }
        if (array_key_exists('errors', $result)) {
            if (!is_array($result['errors']) || !array_is_list($result['errors'])) {
                throw new \UnexpectedValueException('Sendtern response contains invalid batch errors');
            }
            foreach ($result['errors'] as $error) {
                if (!is_int($error['index'] ?? null) || $error['index'] < 0 || $error['index'] >= count($messages)
                    || !is_string($error['message'] ?? null)) {
                    throw new \UnexpectedValueException('Sendtern response contains an invalid batch error');
                }
            }
        }
        return $result;
    }

    private function exchange(
        string $method,
        string $path,
        array|object|null $payload = null,
        ?string $idempotencyKey = null,
        bool $permissive = false,
        bool $binary = false,
        bool $native = false,
    ): array|string|null {
        $headers = ['Authorization: Bearer ' . $this->key, 'Accept: ' . ($binary ? 'application/octet-stream' : 'application/json')];
        if ($idempotencyKey !== null && $idempotencyKey !== '') {
            if (!preg_match('/\A[\x20-\x7E]{1,256}\z/', $idempotencyKey) || trim($idempotencyKey) === '') {
                throw new \InvalidArgumentException('Invalid Sendtern idempotency key');
            }
            $headers[] = 'Idempotency-Key: ' . $idempotencyKey;
        }
        if ($permissive) {
            $headers[] = 'X-Batch-Validation: permissive';
        }
        if ($payload !== null) {
            $headers[] = 'Content-Type: application/json';
        }

        $retryAfter = null;
        $response = '';
        $tooLarge = false;
        $handle = curl_init($this->baseUrl . $path);
        if ($handle === false) {
            throw new \RuntimeException('Could not initialize the Sendtern HTTP request');
        }

        $options = [
            CURLOPT_CUSTOMREQUEST => $method,
            CURLOPT_HTTPHEADER => $headers,
            CURLOPT_FOLLOWLOCATION => false,
            CURLOPT_PROTOCOLS => CURLPROTO_HTTP | CURLPROTO_HTTPS,
            CURLOPT_TIMEOUT => $this->timeout,
            CURLOPT_HEADERFUNCTION => static function ($handle, string $line) use (&$retryAfter): int {
                if (str_starts_with($line, 'HTTP/')) {
                    $retryAfter = null;
                } elseif (stripos($line, 'Retry-After:') === 0) {
                    $retryAfter = trim(substr($line, strlen('Retry-After:')));
                }
                return strlen($line);
            },
            CURLOPT_WRITEFUNCTION => static function ($handle, string $chunk) use (&$response, &$tooLarge): int {
                $length = strlen($chunk);
                if (strlen($response) + $length > self::MAX_RESPONSE_BYTES) {
                    $tooLarge = true;
                    return 0;
                }
                $response .= $chunk;
                return $length;
            },
        ];
        if ($payload !== null) {
            $options[CURLOPT_POSTFIELDS] = json_encode($payload, JSON_THROW_ON_ERROR);
        }
        if (!curl_setopt_array($handle, $options)) {
            throw new \RuntimeException('Could not configure the Sendtern HTTP request');
        }
        if (curl_exec($handle) === false) {
            if ($tooLarge) {
                throw new \UnexpectedValueException('Sendtern response exceeded the size limit');
            }
            throw new \RuntimeException('Sendtern HTTP request failed: ' . curl_error($handle), curl_errno($handle));
        }
        $status = curl_getinfo($handle, CURLINFO_RESPONSE_CODE);

        if ($status >= 200 && $status < 300) {
            if ($binary) {
                return $response;
            }
            if ($status === 204) {
                return null;
            }
            $body = json_decode($response, true, 512, JSON_THROW_ON_ERROR);
            if (!is_array($body) || (!$native && array_is_list($body))) {
                throw new \UnexpectedValueException('Sendtern returned an invalid JSON response');
            }
            return $body;
        }

        $body = json_decode($response, true);
        $code = $body['name'] ?? $body['error']['code'] ?? null;
        $message = $body['message'] ?? null;
        throw new ApiException($status, is_string($code) ? $code : null, $retryAfter, $body,
            is_string($message) && $message !== '' ? $message : "Sendtern request failed (HTTP {$status})");
    }
}
