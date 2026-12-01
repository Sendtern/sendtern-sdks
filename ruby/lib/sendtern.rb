require "json"
require "net/http"
require "timeout"
require "uri"
require_relative "sendtern/native_path"

module Sendtern
  class Error < StandardError
    attr_reader :status, :code, :retry_after, :body

    def initialize(status, body, retry_after)
      @status = status
      @body = body
      @retry_after = retry_after
      details = body.is_a?(Hash) ? body : {}
      nested = details["error"]
      code = details["name"] || (nested["code"] if nested.is_a?(Hash))
      @code = code if code.is_a?(String)
      message = details["message"]
      super(message.is_a?(String) && !message.empty? ? message : "Sendtern request failed (HTTP #{status})")
    end
  end

  class ResponseError < StandardError; end

  class Client
    attr_reader :emails

    def initialize(api_key, base_url: "https://sendtern.com", timeout: 10)
      key = api_key.strip if api_key.is_a?(String)
      raise ArgumentError, "A valid Sendtern API key is required" unless key&.match?(/\A[\x21-\x7e]+\z/)
      unless timeout.is_a?(Numeric) && timeout.finite? && timeout.positive?
        raise ArgumentError, "The timeout must be a positive number of seconds"
      end

      base = URI.parse(base_url)
      unless base.is_a?(URI::HTTP) && base.host && !base.userinfo && !base.query && !base.fragment
        raise ArgumentError, "Invalid Sendtern base URL"
      end

      @emails = Emails.new(key, base.to_s.sub(%r{/+\z}, ""), timeout)
    rescue URI::InvalidURIError
      raise ArgumentError, "Invalid Sendtern base URL"
    end

    # Calls a native JSON endpoint. HTTP 204 returns nil.
    def request(method, path, body: nil, idempotency_key: nil)
      @emails.request(method, path, body: body, idempotency_key: idempotency_key)
    end

    # Returns the original bytes of a native binary endpoint.
    def download(path)
      @emails.download(path)
    end
  end

  class Emails
    MAX_RESPONSE_BYTES = 8 * 1024 * 1024

    def initialize(key, endpoint, timeout)
      @key = key
      @endpoint = endpoint
      @timeout = timeout
    end

    def send(message, idempotency_key: nil)
      with_id(exchange(Net::HTTP::Post, "/emails", message, idempotency_key))
    end

    def send_batch(messages, idempotency_key: nil)
      batch(messages, idempotency_key, permissive: false)
    end

    def send_batch_permissive(messages, idempotency_key: nil)
      batch(messages, idempotency_key, permissive: true)
    end

    def get(id)
      unless id.is_a?(String) && id.match?(/\A[A-Za-z0-9_-]+\z/)
        raise ArgumentError, "Invalid email ID"
      end

      email = with_id(exchange(Net::HTTP::Get, "/emails/#{id}"))
      raise ResponseError, "Sendtern response is missing the last email event" unless email["last_event"].is_a?(String)

      email
    end

    def capture(message, idempotency_key: nil)
      with_id(exchange(Net::HTTP::Post, "/test/emails", message, idempotency_key))
    end

    def list(limit: nil, after: nil, q: nil, status: nil)
      query = URI.encode_www_form({ limit: limit, after: after, q: q, status: status }.compact)
      exchange(Net::HTTP::Get, query.empty? ? "/emails" : "/emails?#{query}")
    end

    def request(method, path, body: nil, idempotency_key: nil)
      NativePath.validate(path)
      request_class = {
        "GET" => Net::HTTP::Get, "POST" => Net::HTTP::Post, "PATCH" => Net::HTTP::Patch, "DELETE" => Net::HTTP::Delete
      }.fetch(method) { raise ArgumentError, "Unsupported Sendtern HTTP method" }
      writes = ["POST", "PATCH"].include?(method)
      raise ArgumentError, "A request body requires POST or PATCH" if !body.nil? && !writes

      exchange(request_class, path, writes && body.nil? ? {} : body, idempotency_key, native: true)
    end

    def download(path)
      NativePath.validate(path)
      exchange(Net::HTTP::Get, path, binary: true)
    end

    private

    def with_id(result)
      id = result["id"] if result.is_a?(Hash)
      raise ResponseError, "Sendtern response is missing the email ID" unless id.is_a?(String) && !id.strip.empty?

      result
    end

    def batch(messages, idempotency_key, permissive:)
      raise ArgumentError, "A batch must be an array of messages" unless messages.is_a?(Array)

      result = exchange(Net::HTTP::Post, "/emails/batch", messages, idempotency_key, permissive: permissive)
      raise ResponseError, "Sendtern response is missing the batch data" unless result["data"].is_a?(Array)

      result["data"].each { |item| with_id(item) }
      if result.key?("errors") && (!result["errors"].is_a?(Array) || result["errors"].any? do |item|
        !item.is_a?(Hash) || !item["index"].is_a?(Integer) || !item["index"].between?(0, messages.length - 1) ||
          !item["message"].is_a?(String)
      end)
        raise ResponseError, "Sendtern response contains invalid batch errors"
      end
      result
    end

    def exchange(method, path, payload = nil, idempotency_key = nil, permissive: false, binary: false, native: false)
      uri = URI(@endpoint + path)
      req = method.new(uri, { "Authorization" => "Bearer #{@key}", "Accept" => (binary ? "application/octet-stream" : "application/json") })
      unless payload.nil?
        req["Content-Type"] = "application/json"
        req.body = JSON.generate(payload)
      end
      if idempotency_key && idempotency_key != ""
        unless idempotency_key.is_a?(String) && idempotency_key.match?(/\A[\x20-\x7e]{1,256}\z/) && !idempotency_key.strip.empty?
          raise ArgumentError, "Invalid Sendtern idempotency key"
        end
        req["Idempotency-Key"] = idempotency_key
      end
      req["X-Batch-Validation"] = "permissive" if permissive

      content = +"".b
      http = Net::HTTP.new(uri.hostname, uri.port)
      http.use_ssl = uri.scheme == "https"
      http.open_timeout = http.read_timeout = http.write_timeout = @timeout
      http.max_retries = 0
      response = Timeout.timeout(@timeout) do
        http.start do
          http.request(req) do |incoming|
            incoming.read_body do |chunk|
              raise ResponseError, "Sendtern response exceeded the size limit" if content.bytesize + chunk.bytesize > MAX_RESPONSE_BYTES

              content << chunk
            end
          end
        end
      end
      if response.is_a?(Net::HTTPSuccess)
        return content if binary
        return nil if response.code == "204"
      end
      body = begin
        JSON.parse(content)
      rescue JSON::ParserError
        raise ResponseError, "Sendtern returned an invalid JSON response" if response.is_a?(Net::HTTPSuccess)

        nil
      end
      raise Error.new(response.code.to_i, body, response["Retry-After"]) unless response.is_a?(Net::HTTPSuccess)
      raise ResponseError, "Sendtern returned an invalid JSON response" unless body.is_a?(Hash) || (native && body.is_a?(Array))

      body
    end
  end
end
