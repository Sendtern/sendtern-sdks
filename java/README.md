# Sendtern for Java

Requires Java 17 or later. Download the [release JAR](https://github.com/Sendtern/sendtern-sdks/releases/download/v0.3.0/sendtern-0.3.0.jar) and add it to your compile and runtime classpaths. The JAR includes its JSON dependency.

Save this example as SendExample.java and set the SENDTERN_API_KEY environment variable. Use a sender on a verified domain for live delivery.

~~~java
import com.sendtern.Sendtern;
import java.util.Map;

class SendExample {
    public static void main(String[] args) throws Exception {
        var client = new Sendtern(System.getenv("SENDTERN_API_KEY"));
        var message = Map.of(
            "from", "Acme <hello@mail.example.com>",
            "to", "you@example.com",
            "subject", "Welcome",
            "text", "Thanks for signing up."
        );
        var sent = client.send(message, "welcome-account-123");
        System.out.println(sent.id());
    }
}
~~~

~~~sh
java --class-path sendtern-0.3.0.jar SendExample.java
~~~

## Email operations

| Method | Result |
| --- | --- |
| send(message, key) | Queues an email and returns its ID |
| sendBatch(messages, key) | Queues up to 100 emails and returns their IDs in data() |
| sendBatchPermissive(messages, key) | Returns accepted IDs in data() and skipped rows in errors(), with zero-based indexes |
| get(id) | Returns the email details and delivery events as a map |
| capture(message, key) | Captures an email in Email Playground without sending it |

Pass request fields as a Map using the API's field names, such as reply_to. Use a full-access API key for get(id). To target a self-hosted installation, pass its base URL as the second constructor argument.

In strict batches, a failing row rolls back the batch. Permissive batches skip rows that fail validation and require at least one valid row. Batches exclude attachments and scheduling.

If you retry after a timeout or another uncertain result, send the same payload and idempotency key. A nonempty key must contain 1–256 printable ASCII characters with no leading or trailing spaces. Omit the argument when you do not need an idempotency key.

API errors throw ApiException, which exposes status(), code(), and retryAfter(). Transport failures and invalid success responses throw IOException. The HTTP exchange has a ten-second timeout, including response download.

[SDK guide](https://sendtern.com/docs/sdks) · [API reference](https://sendtern.com/docs/api-introduction)

## Build and test

Run from the Java package directory.

~~~sh
mvn package
java --class-path target/sendtern-0.3.0.jar test/ContractTest.java
~~~
