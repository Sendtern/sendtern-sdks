<?php
declare(strict_types=1);

namespace Sendtern;

final class ApiException extends \RuntimeException
{
    public function __construct(
        public readonly int $status,
        public readonly ?string $errorCode,
        public readonly ?string $retryAfter,
        public readonly mixed $body,
        string $message,
    ) {
        parent::__construct($message, $status);
    }
}
