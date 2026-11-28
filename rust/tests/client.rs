use sendtern::{Client, Error};
use serde_json::{json, Value};
use std::collections::BTreeMap;
use std::io::{BufRead, BufReader, Read, Write};
use std::net::TcpListener;
use std::thread::{self, JoinHandle};
use std::time::Duration;

struct Request {
    line: String,
    headers: BTreeMap<String, String>,
    body: Vec<u8>,
}

fn mock(
    responses: Vec<(&'static str, &'static str, String)>,
) -> (String, JoinHandle<Vec<Request>>) {
    let listener = TcpListener::bind("127.0.0.1:0").unwrap();
    let address = format!("http://{}", listener.local_addr().unwrap());
    let handle = thread::spawn(move || {
        responses
            .into_iter()
            .map(|(status, headers, body)| {
                let (mut socket, _) = listener.accept().unwrap();
                socket.set_read_timeout(Some(Duration::from_secs(2))).unwrap();
                socket.set_write_timeout(Some(Duration::from_secs(2))).unwrap();
                let mut reader = BufReader::new(&mut socket);
                let mut line = String::new();
                reader.read_line(&mut line).unwrap();
                let mut request_headers = BTreeMap::new();
                loop {
                    let mut header = String::new();
                    assert!(reader.read_line(&mut header).unwrap() > 0);
                    if header == "\r\n" {
                        break;
                    }
                    let (name, value) = header.split_once(':').unwrap();
                    request_headers.insert(name.to_ascii_lowercase(), value.trim().to_owned());
                }
                let length = request_headers
                    .get("content-length")
                    .map_or(0, |value| value.parse().unwrap());
                let mut request_body = vec![0; length];
                reader.read_exact(&mut request_body).unwrap();

                write!(
                    socket,
                    "HTTP/1.1 {status}\r\nContent-Type: application/json\r\nContent-Length: {}\r\nConnection: close\r\n{headers}\r\n",
                    body.len()
                )
                .unwrap();
                // The client may close a large response as soon as it reaches its read limit.
                let _ = socket.write_all(body.as_bytes());
                Request {
                    line: line.trim_end().to_owned(),
                    headers: request_headers,
                    body: request_body,
                }
            })
            .collect()
    });
    (address, handle)
}

#[test]
fn email_operations_send_the_expected_requests() {
    let id = r#"{"id":"mail_1"}"#;
    let detail = r#"{"object":"email","id":"mail_1","from":"sender@example.test","to":["recipient@example.test"],
        "cc":[],"bcc":[],"reply_to":[],"subject":"Test","created_at":"2026-01-02T03:04:05.000Z",
        "updated_at":"2026-01-02T03:04:05.000Z","last_event":"captured","mode":"sandbox","tags":[],
        "text":"Hello, 🌍","html":null,"error":null,"events":[{"kind":"captured","created_at":"2026-01-02T03:04:05.000Z","detail":null}],
        "new_api_field":true}"#;
    let responses = [
        id,
        id,
        r#"{"data":[{"id":"mail_1"},{"id":"mail_2"}]}"#,
        r#"{"data":[{"id":"mail_1"}],"errors":[{"index":1,"message":"invalid recipient"}]}"#,
        detail,
        detail,
    ];
    let (base_url, server) = mock(
        responses
            .into_iter()
            .map(|body| ("200 OK", "", body.to_owned()))
            .collect(),
    );
    let client = Client::with_base_url(" test-key ", &format!("{base_url}/sandbox/")).unwrap();
    let message = json!({"text": "Hello, 🌍"});
    let messages = [&message, &message];
    let key = Some("message-key");

    assert_eq!(client.send(&message, key).unwrap().id, "mail_1");
    assert_eq!(client.capture(&message, key).unwrap().id, "mail_1");
    assert_eq!(client.send_batch(&messages, key).unwrap().data.len(), 2);
    let batch = client.send_batch_permissive(&messages, key).unwrap();
    assert_eq!(batch.data.len(), 1);
    assert_eq!(batch.errors[0].index, 1);
    assert_eq!(batch.errors[0].message, "invalid recipient");
    assert_eq!(client.get("mail_1").unwrap()["new_api_field"], true);
    let typed = client.get_email("mail_1").unwrap();
    assert_eq!(typed.last_event, "captured");
    assert_eq!(typed.created_at, "2026-01-02T03:04:05.000Z");
    assert_eq!(typed.events[0].kind, "captured");
    assert_eq!(typed.events[0].detail, None);
    assert_eq!(typed.html, None);

    let requests = server.join().unwrap();
    let paths = [
        "POST /sandbox/emails HTTP/1.1",
        "POST /sandbox/test/emails HTTP/1.1",
        "POST /sandbox/emails/batch HTTP/1.1",
        "POST /sandbox/emails/batch HTTP/1.1",
        "GET /sandbox/emails/mail_1 HTTP/1.1",
        "GET /sandbox/emails/mail_1 HTTP/1.1",
    ];
    for (request, path) in requests.iter().zip(paths) {
        assert_eq!(request.line, path);
        assert_eq!(request.headers["authorization"], "Bearer test-key");
        assert_eq!(request.headers["accept"], "application/json");
        if path.starts_with("POST") {
            assert_eq!(request.headers["content-type"], "application/json");
            assert_eq!(request.headers["idempotency-key"], "message-key");
            let body = serde_json::from_slice::<Value>(&request.body).unwrap();
            if path.contains("/batch") {
                assert_eq!(body, json!(messages));
            } else {
                assert_eq!(body, message);
            }
        } else {
            assert!(request.body.is_empty());
            assert!(!request.headers.contains_key("idempotency-key"));
        }
    }
    assert!(!requests[2].headers.contains_key("x-batch-validation"));
    assert_eq!(requests[3].headers["x-batch-validation"], "permissive");
}

#[test]
fn api_error_metadata_survives_non_json_and_redirect_responses() {
    let (base_url, server) = mock(vec![
        (
            "307 Temporary Redirect",
            "Location: /unexpected\r\n",
            String::new(),
        ),
        (
            "429 Too Many Requests",
            "Retry-After: 30\r\n",
            r#"{"name":"rate_limit","message":"Slow down","statusCode":200}"#.into(),
        ),
        (
            "502 Bad Gateway",
            "Retry-After: Wed, 21 Oct 2026 07:28:00 GMT\r\n",
            "<p>upstream unavailable</p>".repeat(64 * 1024),
        ),
    ]);
    let client = Client::with_base_url("test-key", &base_url).unwrap();
    let redirected = client.send(&json!({}), None).unwrap_err();
    assert!(matches!(redirected, Error::Api { status: 307, .. }));
    let throttled = client.get("throttled").unwrap_err();
    assert!(matches!(
        throttled,
        Error::Api { status: 429, code: Some(code), message, retry_after: Some(after) }
            if code == "rate_limit" && message == "Slow down" && after == "30"
    ));
    let upstream = client.get("gateway").unwrap_err();
    assert!(matches!(
        upstream,
        Error::Api { status: 502, code: None, message, retry_after: Some(after) }
            if message == "Sendtern request failed (HTTP 502)"
                && after == "Wed, 21 Oct 2026 07:28:00 GMT"
    ));
    assert_eq!(
        server.join().unwrap()[1].line,
        "GET /emails/throttled HTTP/1.1"
    );
}

#[test]
fn rejects_malformed_or_oversized_success_responses() {
    let bodies = [
        String::new(),
        "null".into(),
        "{}".into(),
        r#"{"id":""}"#.into(),
        r#"{"id":42}"#.into(),
        r#"{"id":"mail_1"}{}"#.into(),
        format!(r#"{{"id":"mail_1"}}{}"#, " ".repeat(8 << 20)),
    ];
    let (base_url, server) = mock(
        bodies
            .into_iter()
            .map(|body| ("200 OK", "", body))
            .collect(),
    );
    let client = Client::with_base_url("test-key", &base_url).unwrap();
    for _ in 0..6 {
        assert!(matches!(
            client.send(&json!({}), None),
            Err(Error::DecodeResponse(_))
        ));
    }
    assert!(matches!(
        client.send(&json!({}), None),
        Err(Error::InvalidResponse(_))
    ));
    server.join().unwrap();
}

#[test]
fn rejects_invalid_configuration_before_any_request() {
    for base_url in [
        "ftp://example.test",
        "https:example.test",
        "https:///example.test",
        "https://u@example.test",
        "https://@example.test",
        "https://example.test?",
        "https://example.test#",
        "https://example.test/#fragment",
    ] {
        assert!(
            matches!(
                Client::with_base_url("test-key", base_url),
                Err(Error::Configuration(_))
            ),
            "accepted {base_url}",
        );
    }
    assert!(matches!(
        Client::new("key\ninvalid"),
        Err(Error::Configuration(_))
    ));
    let client = Client::with_base_url("test-key", "http://127.0.0.1:0").unwrap();
    assert!(matches!(
        client.get("../emails"),
        Err(Error::Configuration(_))
    ));
    assert!(matches!(
        client.send(&json!({}), Some("  ")),
        Err(Error::Configuration(_))
    ));
}
