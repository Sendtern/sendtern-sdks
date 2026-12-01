require "sendtern"

def check(condition)
  raise "Sendtern smoke test failed" unless condition
end

client = Sendtern::Client.new(ENV.fetch("SENDTERN_API_KEY"), base_url: ENV.fetch("SENDTERN_BASE_URL")).emails
mail = { from: "sandbox@sendtern.test", to: "demo@example.test", subject: "ruby", text: "Hello, 🌍" }
key = "sdk-ruby-send"
first = client.send(mail, idempotency_key: key)
check(first.fetch("id"))
check(client.send(mail, idempotency_key: key) == first)
lookup = client.get(first.fetch("id"))
check(lookup.fetch("subject") == mail[:subject] && lookup.fetch("last_event") == "queued")
check(client.send_batch([mail, mail], idempotency_key: "sdk-ruby-batch").fetch("data").length == 2)
mixed = [mail, mail.merge(to: "invalid")]
begin
  client.send_batch(mixed, idempotency_key: "sdk-ruby-strict")
  raise "strict batch accepted an invalid row"
rescue Sendtern::Error => error
  check(error.status == 422)
end
partial = client.send_batch_permissive(mixed, idempotency_key: "sdk-ruby-permissive")
check(partial.fetch("data").length == 1 && partial.fetch("errors").map { |error| error.fetch("index") } == [1])
check(client.send_batch_permissive(mixed, idempotency_key: "sdk-ruby-permissive") == partial)
check(client.capture(mail, idempotency_key: "sdk-ruby-capture").fetch("id"))
begin
  client.send(mail.merge(subject: "changed"), idempotency_key: key)
  raise "expected an idempotency conflict"
rescue Sendtern::Error => error
  check(error.status == 409 && error.code)
end

if (fixture = ENV["SENDTERN_SDK_TRANSPORT_FIXTURE"])
  %w[rate redirect].zip([429, 307]).each do |scenario, status|
    emails = Sendtern::Client.new(ENV.fetch("SENDTERN_API_KEY"), base_url: "#{fixture}/#{scenario}").emails
    begin
      emails.send(mail)
      raise "expected HTTP #{status}"
    rescue Sendtern::Error => error
      check(error.status == status)
      check(error.code == "rate_limit" && error.retry_after == "3") if status == 429
    end
  end
  begin
    Sendtern::Client.new(ENV.fetch("SENDTERN_API_KEY"), base_url: "#{fixture}/invalid").emails.send(mail)
    raise "accepted a malformed success response"
  rescue Sendtern::ResponseError
    nil
  end
end

page = client.list(limit: 1, q: "ruby")
check(page.fetch("has_more") && page.fetch("data").first.fetch("subject") == "ruby")
if (capture_id = ENV["SENDTERN_SDK_CAPTURE_ID"])
  api = Sendtern::Client.new(ENV.fetch("SENDTERN_API_KEY"), base_url: ENV.fetch("SENDTERN_BASE_URL"))
  path = "/test/emails/#{capture_id}"
  check(api.request("GET", path).fetch("id") == capture_id)
  check(api.download(path + "/attachments/0").bytes == [0, 255, 10, 13])
  check(api.request("GET", "/templates").is_a?(Array))
  email = "ruby+blocked@example.test"
  check(api.request("POST", "/suppressions", body: { email: email }).fetch("email") == email)
  check(api.request("DELETE", "/suppressions/ruby%2Bblocked%40example.test").nil?)
  begin
    api.download("/emails/%2E%2e/internal")
    raise "accepted a path outside the native API"
  rescue ArgumentError
    nil
  end
end
