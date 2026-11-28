# Sendtern for Ruby

Requires Ruby 3.1 or later. Download the gem and install it with RubyGems.

```sh
curl -fLO https://github.com/Sendtern/sendtern-sdks/releases/download/v0.2.0/sendtern-0.2.0.gem
gem install --local sendtern-0.2.0.gem
```

Set `SENDTERN_API_KEY` in your server environment. Save this example as
`sendtern_example.rb` and run `ruby sendtern_example.rb`.

```ruby
require "sendtern"

emails = Sendtern::Client.new(ENV.fetch("SENDTERN_API_KEY")).emails
result = emails.capture({
  from: "sandbox@sendtern.test",
  to: "you@example.com",
  subject: "Sendtern integration check",
  text: "This message was captured by Sendtern."
})
puts result.fetch("id")
```

Open [Email Playground](https://sendtern.com/dashboard/playground) to inspect the
message. To deliver an email, use `emails.send(message, idempotency_key: key)`
with a sender address on a verified domain. Use `send_batch` for strict validation
or `send_batch_permissive` to receive accepted IDs and indexed validation errors.
Use a full-access key with `get(id)` to look up the email's `last_event`.

`Sendtern::Error` exposes `status`, `code`, and `retry_after` for HTTP failures.
`Sendtern::ResponseError` indicates an invalid successful response or a response
whose body exceeded the SDK limit.

See the [SDK guide](https://sendtern.com/docs/sdks) and [API reference](https://sendtern.com/docs/api-introduction).
