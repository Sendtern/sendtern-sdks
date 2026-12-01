<?php
declare(strict_types=1);

namespace Sendtern;

/** @internal */
final class NativePath
{
    public static function validate(string $path): void
    {
        $pathname = explode('?', $path, 2)[0];
        if (preg_match('~[^\x21-\x7e]|[#\\\\]|%(?![a-f0-9]{2})~i', $path)
            || !preg_match('~\A/(?:emails|test/emails|receiving/emails|templates|suppressions|domains|api-keys|events)(?:/|\z)~', $pathname)
            || preg_match('~//|(?:\A|/)\.{1,2}(?:/|\z)|%(?:2e|2f|5c)~i', $pathname)) {
            throw new \InvalidArgumentException('Expected a native Sendtern API path with encoded query parameters');
        }
    }
}
