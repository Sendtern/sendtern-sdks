import com.sendtern.Sendtern;
import com.sendtern.ApiException;
import java.util.HashMap;
import java.util.List;
import java.util.Map;

class Smoke {
    static void check(boolean condition) {
        if (!condition) throw new AssertionError("Sendtern smoke test failed");
    }

    public static void main(String[] args) throws Exception {
        var client = new Sendtern(System.getenv("SENDTERN_API_KEY"), System.getenv("SENDTERN_BASE_URL"));
        var mail = new HashMap<>(Map.of("from", "sandbox@sendtern.test", "to", "demo@example.test",
                "subject", "java", "text", "Hello, 🌍"));
        var key = "sdk-java-send";
        var first = client.send(mail, key);
        check(!first.id().isEmpty());
        check(client.send(mail, key).equals(first));
        var lookup = client.get(first.id());
        check(lookup.get("subject").equals(mail.get("subject")) && lookup.get("last_event").equals("queued"));
        check(client.sendBatch(List.of(mail, mail), "sdk-java-batch").data().size() == 2);
        var invalid = new HashMap<>(mail);
        invalid.put("to", "invalid");
        var mixed = List.of(mail, invalid);
        try {
            client.sendBatch(mixed, "sdk-java-strict");
            throw new AssertionError("strict batch accepted an invalid row");
        } catch (ApiException error) {
            check(error.status() == 422);
        }
        var partial = client.sendBatchPermissive(mixed, "sdk-java-permissive");
        check(partial.data().size() == 1 && partial.errors().size() == 1 && partial.errors().get(0).index() == 1);
        check(client.sendBatchPermissive(mixed, "sdk-java-permissive").equals(partial));
        check(!client.capture(mail, "sdk-java-capture").id().isEmpty());
        mail.put("subject", "changed");
        try {
            client.send(mail, key);
            throw new AssertionError("expected an idempotency conflict");
        } catch (ApiException error) {
            check(error.status() == 409 && error.code() != null);
        }
    }
}
