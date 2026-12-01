package com.sendtern;

import com.google.gson.Gson;
import com.google.gson.GsonBuilder;
import com.google.gson.JsonArray;
import com.google.gson.JsonElement;
import com.google.gson.JsonObject;
import com.google.gson.JsonParseException;
import com.google.gson.Strictness;
import com.google.gson.reflect.TypeToken;
import java.io.IOException;
import java.lang.reflect.Type;
import java.net.URI;
import java.net.URLEncoder;
import java.net.http.HttpClient;
import java.net.http.HttpRequest;
import java.net.http.HttpResponse;
import java.net.http.HttpTimeoutException;
import java.nio.ByteBuffer;
import java.nio.charset.StandardCharsets;
import java.time.Duration;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;
import java.util.Objects;
import java.util.concurrent.CompletionStage;
import java.util.concurrent.ExecutionException;
import java.util.concurrent.Flow;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.TimeoutException;
import java.util.function.Function;
import java.util.regex.Pattern;

/** Thread-safe client for the native Sendtern email API. */
public final class Sendtern {
    private static final Gson JSON = new GsonBuilder().setStrictness(Strictness.STRICT).create();
    private static final Type EMAIL = new TypeToken<Map<String, Object>>() {}.getType();
    private static final Pattern BEARER_TOKEN = Pattern.compile("[A-Za-z0-9._~+/-]+=*");
    private static final Pattern EMAIL_ID = Pattern.compile("[A-Za-z0-9_-]+");
    private static final Pattern IDEMPOTENCY_KEY = Pattern.compile("[!-~](?:[ -~]{0,254}[!-~])?");
    private static final Pattern API_PATH = Pattern.compile("/(?:emails|test/emails|receiving/emails|templates|suppressions|domains|api-keys|events)(?:/|$)");
    private static final Pattern UNSAFE_PATH = Pattern.compile("//|(?:^|/)\\.{1,2}(?:/|$)|%(?:2e|2f|5c)", Pattern.CASE_INSENSITIVE);
    private static final Pattern INVALID_URI = Pattern.compile("[^!-~]|[#\\\\]|%(?![0-9a-f]{2})", Pattern.CASE_INSENSITIVE);
    private static final Duration TIMEOUT = Duration.ofSeconds(10);
    private static final int MAX_RESPONSE_BYTES = 4 * 1024 * 1024;
    private static final HttpClient HTTP = HttpClient.newBuilder()
            .connectTimeout(TIMEOUT)
            .followRedirects(HttpClient.Redirect.NEVER)
            .build();

    private final String key;
    private final String endpoint;

    public record EmailId(String id) {}
    public record BatchResult(List<EmailId> data) {}
    public record BatchError(int index, String message) {}
    public record PermissiveBatchResult(List<EmailId> data, List<BatchError> errors) {}

    public Sendtern(String apiKey) {
        this(apiKey, "https://sendtern.com");
    }

    public Sendtern(String apiKey, String baseUrl) {
        if (apiKey == null || !BEARER_TOKEN.matcher(apiKey.strip()).matches()) {
            throw new IllegalArgumentException("A valid Sendtern API key is required");
        }
        if (baseUrl == null) {
            throw new IllegalArgumentException("A Sendtern base URL is required");
        }
        URI uri;
        try {
            uri = URI.create(baseUrl);
        } catch (IllegalArgumentException ignored) {
            throw new IllegalArgumentException("Invalid Sendtern base URL");
        }
        if (!("http".equalsIgnoreCase(uri.getScheme()) || "https".equalsIgnoreCase(uri.getScheme()))
                || uri.getHost() == null || uri.getRawUserInfo() != null
                || uri.getRawQuery() != null || uri.getRawFragment() != null || uri.getPort() > 65535) {
            throw new IllegalArgumentException("Invalid Sendtern base URL");
        }
        key = apiKey.strip();
        endpoint = uri.toASCIIString().replaceFirst("/+$", "");
    }

    public EmailId send(Map<String, ?> message) throws IOException, InterruptedException {
        return send(message, null);
    }

    public EmailId send(Map<String, ?> message, String idempotencyKey) throws IOException, InterruptedException {
        return request("POST", "/emails", Objects.requireNonNull(message, "message"), idempotencyKey, false, Sendtern::readId);
    }

    public BatchResult sendBatch(List<? extends Map<String, ?>> messages) throws IOException, InterruptedException {
        return sendBatch(messages, null);
    }

    public BatchResult sendBatch(List<? extends Map<String, ?>> messages, String idempotencyKey) throws IOException, InterruptedException {
        return request("POST", "/emails/batch", Objects.requireNonNull(messages, "messages"), idempotencyKey, false,
                result -> new BatchResult(readBatchData(result)));
    }

    public PermissiveBatchResult sendBatchPermissive(List<? extends Map<String, ?>> messages)
            throws IOException, InterruptedException {
        return sendBatchPermissive(messages, null);
    }

    /** Queues valid rows and returns errors for skipped rows, indexed from zero. */
    public PermissiveBatchResult sendBatchPermissive(List<? extends Map<String, ?>> messages, String idempotencyKey)
            throws IOException, InterruptedException {
        return request("POST", "/emails/batch", Objects.requireNonNull(messages, "messages"), idempotencyKey, true,
                result -> new PermissiveBatchResult(readBatchData(result), readBatchErrors(result)));
    }

    public Map<String, Object> get(String id) throws IOException, InterruptedException {
        if (!isEmailId(id)) {
            throw new IllegalArgumentException("Invalid email ID");
        }
        return request("GET", "/emails/" + id, null, null, false, result -> {
            readId(result);
            return JSON.fromJson(result, EMAIL);
        });
    }

    public EmailId capture(Map<String, ?> message) throws IOException, InterruptedException {
        return capture(message, null);
    }

    public EmailId capture(Map<String, ?> message, String idempotencyKey) throws IOException, InterruptedException {
        return request("POST", "/test/emails", Objects.requireNonNull(message, "message"), idempotencyKey, false, Sendtern::readId);
    }

    /** Calls a documented native JSON endpoint. HTTP 204 returns null. */
    public Object request(String method, String path, Object payload, String idempotencyKey)
            throws IOException, InterruptedException {
        validatePath(path);
        if (!List.of("GET", "POST", "PATCH", "DELETE").contains(method)) {
            throw new IllegalArgumentException("Unsupported Sendtern HTTP method");
        }
        boolean writes = "POST".equals(method) || "PATCH".equals(method);
        if (!writes && payload != null) {
            throw new IllegalArgumentException("A request body requires POST or PATCH");
        }
        var response = exchange(method, path, writes && payload == null ? Map.of() : payload, idempotencyKey, false, "application/json");
        if (response.statusCode() == 204) {
            return null;
        }
        try {
            return JSON.fromJson(new String(response.body(), StandardCharsets.UTF_8), Object.class);
        } catch (JsonParseException error) {
            throw new IOException("Sendtern returned an invalid JSON response", error);
        }
    }

    /** Downloads the original bytes of a documented native binary endpoint. */
    public byte[] download(String path) throws IOException, InterruptedException {
        validatePath(path);
        return exchange("GET", path, null, null, false, "application/octet-stream").body();
    }

    /** Lists email summaries with optional filters and a full-access key. */
    public Map<String, Object> list(Integer limit, String after, String query, String status)
            throws IOException, InterruptedException {
        var params = new ArrayList<String>();
        addQuery(params, "limit", limit == null ? null : limit.toString());
        addQuery(params, "after", after);
        addQuery(params, "q", query);
        addQuery(params, "status", status);
        var path = params.isEmpty() ? "/emails" : "/emails?" + String.join("&", params);
        return request("GET", path, null, null, false, result -> JSON.fromJson(result, EMAIL));
    }

    public Map<String, Object> list() throws IOException, InterruptedException {
        return list(null, null, null, null);
    }

    private static void addQuery(List<String> params, String name, String value) {
        if (value != null) {
            params.add(name + "=" + URLEncoder.encode(value, StandardCharsets.UTF_8));
        }
    }

    private static void validatePath(String path) {
        if (path == null || INVALID_URI.matcher(path).find()) {
            throw new IllegalArgumentException("Expected a native Sendtern API path with encoded query parameters");
        }
        var pathname = path.split("\\?", 2)[0];
        if (!API_PATH.matcher(pathname).lookingAt() || UNSAFE_PATH.matcher(pathname).find()) {
            throw new IllegalArgumentException("Expected a native Sendtern API path");
        }
    }

    private <T> T request(String method, String path, Object payload, String idempotencyKey, boolean permissive,
            Function<JsonObject, T> decode) throws IOException, InterruptedException {
        var response = exchange(method, path, payload, idempotencyKey, permissive, "application/json");
        try {
            return decode.apply(readObject(JSON.fromJson(new String(response.body(), StandardCharsets.UTF_8), JsonElement.class)));
        } catch (JsonParseException error) {
            throw new IOException("Sendtern returned an invalid JSON response (HTTP " + response.statusCode() + ")", error);
        }
    }

    private HttpResponse<byte[]> exchange(String method, String path, Object payload, String idempotencyKey,
            boolean permissive, String accept) throws IOException, InterruptedException {
        var request = HttpRequest.newBuilder(URI.create(endpoint + path))
                .header("Authorization", "Bearer " + key)
                .header("Accept", accept);
        if (idempotencyKey != null && !idempotencyKey.isEmpty()) {
            if (!IDEMPOTENCY_KEY.matcher(idempotencyKey).matches()) {
                throw new IllegalArgumentException("Invalid Sendtern idempotency key");
            }
            request.header("Idempotency-Key", idempotencyKey);
        }
        if (permissive) {
            request.header("X-Batch-Validation", "permissive");
        }
        var body = HttpRequest.BodyPublishers.noBody();
        if (payload != null) {
            body = HttpRequest.BodyPublishers.ofString(JSON.toJson(payload));
            request.header("Content-Type", "application/json");
        }
        var response = execute(request.method(method, body).build());
        int status = response.statusCode();
        if (status >= 200 && status < 300) {
            return response;
        }

        JsonObject failure;
        try {
            failure = JSON.fromJson(new String(response.body(), StandardCharsets.UTF_8), JsonObject.class);
        } catch (JsonParseException ignored) {
            failure = null;
        }
        String message = failure == null ? null : stringValue(failure.get("message"));
        throw new ApiException(status, failure == null ? null : stringValue(failure.get("name")),
                message == null || message.isBlank() ? "Sendtern request failed (HTTP " + status + ")" : message,
                response.headers().firstValue("Retry-After").orElse(null));
    }

    private static HttpResponse<byte[]> execute(HttpRequest request) throws IOException, InterruptedException {
        var exchange = HTTP.sendAsync(request, ignored -> new LimitedBody());
        try {
            // Bound the complete exchange, including the response body.
            return exchange.get(TIMEOUT.toMillis(), TimeUnit.MILLISECONDS);
        } catch (TimeoutException error) {
            exchange.cancel(true);
            throw new HttpTimeoutException("Sendtern request timed out");
        } catch (InterruptedException error) {
            exchange.cancel(true);
            throw error;
        } catch (ExecutionException error) {
            if (error.getCause() instanceof IOException io) {
                throw io;
            }
            throw new IOException("Sendtern request failed", error.getCause());
        }
    }

    private static boolean isEmailId(String id) {
        return id != null && EMAIL_ID.matcher(id).matches();
    }

    private static EmailId readId(JsonObject result) {
        String id = stringValue(result.get("id"));
        if (!isEmailId(id)) {
            throw new JsonParseException("Expected an email ID");
        }
        return new EmailId(id);
    }

    private static List<EmailId> readBatchData(JsonObject result) {
        var ids = new ArrayList<EmailId>();
        for (JsonElement item : readArray(result.get("data"))) {
            ids.add(readId(readObject(item)));
        }
        if (ids.isEmpty()) {
            throw new JsonParseException("Expected at least one email ID");
        }
        return List.copyOf(ids);
    }

    private static List<BatchError> readBatchErrors(JsonObject result) {
        if (!result.has("errors")) {
            return List.of();
        }
        var errors = new ArrayList<BatchError>();
        for (JsonElement item : readArray(result.get("errors"))) {
            var error = readObject(item);
            var index = error.get("index");
            String message = stringValue(error.get("message"));
            if (index == null || !index.isJsonPrimitive() || !index.getAsJsonPrimitive().isNumber() || message == null) {
                throw new JsonParseException("Expected a batch error index and message");
            }
            int row;
            try {
                row = Integer.parseInt(index.getAsString());
            } catch (NumberFormatException invalidIndex) {
                throw new JsonParseException("Expected an integer batch error index", invalidIndex);
            }
            if (row < 0) {
                throw new JsonParseException("Expected a nonnegative batch error index");
            }
            errors.add(new BatchError(row, message));
        }
        return List.copyOf(errors);
    }

    private static JsonArray readArray(JsonElement value) {
        if (value == null || !value.isJsonArray()) {
            throw new JsonParseException("Expected a JSON array");
        }
        return value.getAsJsonArray();
    }

    private static JsonObject readObject(JsonElement value) {
        if (value == null || !value.isJsonObject()) {
            throw new JsonParseException("Expected a JSON object");
        }
        return value.getAsJsonObject();
    }

    private static String stringValue(JsonElement value) {
        if (value != null && value.isJsonPrimitive() && value.getAsJsonPrimitive().isString()) {
            return value.getAsString();
        }
        return null;
    }

    private static final class LimitedBody implements HttpResponse.BodySubscriber<byte[]> {
        private final HttpResponse.BodySubscriber<byte[]> body = HttpResponse.BodySubscribers.ofByteArray();
        private Flow.Subscription subscription;
        private int remaining = MAX_RESPONSE_BYTES;

        @Override
        public CompletionStage<byte[]> getBody() {
            return body.getBody();
        }

        @Override
        public void onSubscribe(Flow.Subscription subscription) {
            this.subscription = subscription;
            body.onSubscribe(subscription);
        }

        @Override
        public void onNext(List<ByteBuffer> buffers) {
            if (remaining < 0) {
                return;
            }
            for (ByteBuffer buffer : buffers) {
                remaining -= buffer.remaining();
                if (remaining < 0) {
                    body.onError(new IOException("Sendtern response exceeded 4 MiB"));
                    subscription.cancel();
                    return;
                }
            }
            body.onNext(buffers);
        }

        @Override
        public void onError(Throwable error) {
            body.onError(error);
        }

        @Override
        public void onComplete() {
            body.onComplete();
        }
    }
}
