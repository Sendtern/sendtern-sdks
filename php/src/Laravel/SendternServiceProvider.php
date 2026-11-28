<?php
declare(strict_types=1);

namespace Sendtern\Laravel;

use Illuminate\Support\ServiceProvider;
use Sendtern\Client;

final class SendternServiceProvider extends ServiceProvider
{
    public function register(): void
    {
        $this->app->singleton(Client::class, static function ($app): Client {
            $config = $app['config'];
            return new Client(
                (string) $config->get('services.sendtern.key'),
                $config->get('services.sendtern.base_url') ?? 'https://sendtern.com',
            );
        });
    }
}
