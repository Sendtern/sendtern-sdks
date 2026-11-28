import com.sendtern.ApiException;
import com.sendtern.Sendtern;
import com.sun.net.httpserver.HttpExchange;
import com.sun.net.httpserver.HttpServer;
import java.io.IOException;
import java.net.InetSocketAddress;
import java.net.http.HttpTimeoutException;
import java.nio.charset.StandardCharsets;
import java.util.List;
import java.util.Map;
import java.util.Objects;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicInteger;

class ContractTest {
    public static void main(String[] args) throws Exception {
        var server = HttpServer.create(new InetSocketAddress("127.0.0.1", 0), 0);
        var releaseStalledResponse = new CountDownLatch(1);
        var redirectRequests = new AtomicInteger();
        server.createContext("/prefix/emails", exchange -> {
            try (exchange) {
                var headers = exchange.getRequestHeaders();
                check("Bearer st_local".equals(headers.getFirst("Authorization")), "Missing bearer token");
                check("application/json".equals(headers.getFirst("Accept")), "Missing Accept header");
                if ("/prefix/emails/email-id".equals(exchange.getRequestURI().getPath())) {
                    check("GET".equals(exchange.getRequestMethod()), "Lookup must use GET");
                    respond(exchange, 200, "{\"id\":\"email-id\",\"subject\":\"Welcome\",\"events\":[]}");
                    return;
                }

                check("POST".equals(exchange.getRequestMethod()), "Send must use POST");
                check("application/json".equals(headers.getFirst("Content-Type")), "Missing Content-Type header");
                var input = new String(exchange.getRequestBody().readAllBytes(), StandardCharsets.UTF_8);
                switch (Objects.toString(headers.getFirst("Idempotency-Key"), "")) {
                    case "ordered-batch" -> {
                        check("/prefix/emails/batch".equals(exchange.getRequestURI().getPath()), "Wrong batch path");
                        check("permissive".equals(headers.getFirst("X-Batch-Validation")), "Missing batch validation header");
                        check(input.startsWith("[") && input.contains("Welcome 🌍"), "Expected a UTF-8 batch array");
                        respond(exchange, 200, "{\"data\":[{\"id\":\"email-id\"}],\"errors\":[{\"index\":0,\"message\":\"Invalid sender\"}]}");
                    }
                    case "malformed-id" -> respond(exchange, 200, "{\"id\":123}");
                    case "malformed-batch" -> respond(exchange, 200, "{\"data\":[null]}");
                    case "malformed-error" -> {
                        exchange.getResponseHeaders().add("Retry-After", "17");
                        respond(exchange, 429, "<html>Rate limited</html>");
                    }
                    case "oversized" -> respond(exchange, 200, " ".repeat(4 * 1024 * 1024 + 1));
                    case "redirect" -> {
                        exchange.getResponseHeaders().add("Location", "/redirected");
                        respond(exchange, 307, "");
                    }
                    case "stalled" -> {
                        exchange.sendResponseHeaders(200, 0);
                        exchange.getResponseBody().write('{');
                        exchange.getResponseBody().flush();
                        try {
                            releaseStalledResponse.await(20, TimeUnit.SECONDS);
                        } catch (InterruptedException error) {
                            Thread.currentThread().interrupt();
                        }
                    }
                    default -> {
                        check(headers.getFirst("Idempotency-Key") == null, "Expected an omitted idempotency key");
                        check(input.contains("Welcome 🌍"), "Expected a UTF-8 email");
                        respond(exchange, 200, "{\"id\":\"email-id\"}");
                    }
                }
            } catch (IOException error) {
                // Clients can close the connection after a timeout or a response over the byte limit.
            }
        });
        server.createContext("/redirected", exchange -> {
            redirectRequests.incrementAndGet();
            try (exchange) {
                respond(exchange, 200, "{\"id\":\"redirected\"}");
            }
        });
        server.start();
        try {
            var client = new Sendtern(" st_local ", "http://127.0.0.1:" + server.getAddress().getPort() + "/prefix/");
            var message = Map.of("subject", "Welcome 🌍");
            check("email-id".equals(client.send(message).id()), "Expected an email ID");
            check("email-id".equals(client.send(message, "").id()), "Empty idempotency keys must be omitted");
            check("Welcome".equals(client.get("email-id").get("subject")), "Expected email detail");

            var batch = client.sendBatchPermissive(List.of(message, message), "ordered-batch");
            check(batch.data().equals(List.of(new Sendtern.EmailId("email-id"))), "Expected the accepted row");
            check(batch.errors().equals(List.of(new Sendtern.BatchError(0, "Invalid sender"))), "Expected the skipped row");

            expect(IllegalArgumentException.class, () -> client.send(message, "unsafe\r\nheader"));
            check(expect(IOException.class, () -> client.send(message, "malformed-id"))
                    .getMessage().contains("invalid JSON response"), "Expected an invalid email ID error");
            check(expect(IOException.class, () -> client.sendBatch(List.of(message), "malformed-batch"))
                    .getMessage().contains("invalid JSON response"), "Expected an invalid batch response error");
            var limited = expect(ApiException.class, () -> client.send(message, "malformed-error"));
            check(limited.status() == 429 && limited.code() == null && "17".equals(limited.retryAfter()),
                    "Expected the HTTP status and Retry-After on a non-JSON response");
            var oversized = expect(IOException.class, () -> client.send(message, "oversized"));
            check(oversized.getMessage().contains("exceeded"), "Expected the response byte limit");
            var redirect = expect(ApiException.class, () -> client.send(message, "redirect"));
            check(redirect.status() == 307 && redirectRequests.get() == 0, "Redirects must stay disabled");
            expect(HttpTimeoutException.class, () -> client.send(message, "stalled"));
        } finally {
            releaseStalledResponse.countDown();
            server.stop(0);
        }
    }

    private static void respond(HttpExchange exchange, int status, String body) throws IOException {
        byte[] bytes = body.getBytes(StandardCharsets.UTF_8);
        exchange.sendResponseHeaders(status, bytes.length == 0 ? -1 : bytes.length);
        exchange.getResponseBody().write(bytes);
    }

    private static void check(boolean condition, String message) {
        if (!condition) {
            throw new AssertionError(message);
        }
    }

    private static <T extends Exception> T expect(Class<T> type, Attempt attempt) throws Exception {
        try {
            attempt.run();
        } catch (Exception error) {
            if (type.isInstance(error)) {
                return type.cast(error);
            }
            throw error;
        }
        throw new AssertionError("Expected " + type.getSimpleName());
    }

    @FunctionalInterface
    private interface Attempt {
        void run() throws Exception;
    }
}
