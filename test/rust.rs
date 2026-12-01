use sendtern::{ApiMethod, Client, Error, ListOptions};
use serde_json::json;

fn main() -> Result<(), Box<dyn std::error::Error>> {
    let client = Client::with_base_url(
        std::env::var("SENDTERN_API_KEY")?,
        &std::env::var("SENDTERN_BASE_URL")?,
    )?;
    let mail = json!({"from": "sandbox@sendtern.test", "to": "demo@example.test", "subject": "rust", "text": "Hello, 🌍"});
    let key = Some("sdk-rust-send");
    let first = client.send(&mail, key)?;
    assert!(!first.id.is_empty());
    assert_eq!(client.send(&mail, key)?.id, first.id);
    let lookup = client.get(&first.id)?;
    assert_eq!(lookup["subject"], mail["subject"]);
    assert_eq!(lookup["last_event"], "queued");
    assert_eq!(
        client
            .send_batch(&[&mail, &mail], Some("sdk-rust-batch"))?
            .data
            .len(),
        2
    );
    let mut invalid = mail.clone();
    invalid["to"] = json!("invalid");
    let mixed = [&mail, &invalid];
    assert!(matches!(
        client.send_batch(&mixed, Some("sdk-rust-strict")),
        Err(Error::Api { status: 422, .. })
    ));
    let partial = client.send_batch_permissive(&mixed, Some("sdk-rust-permissive"))?;
    assert_eq!(partial.data.len(), 1);
    assert_eq!(
        partial
            .errors
            .iter()
            .map(|error| error.index)
            .collect::<Vec<_>>(),
        vec![1]
    );
    let replayed = client.send_batch_permissive(&mixed, Some("sdk-rust-permissive"))?;
    assert_eq!(replayed.data[0].id, partial.data[0].id);
    assert!(!client
        .capture(&mail, Some("sdk-rust-capture"))?
        .id
        .is_empty());
    let page = client.list(&ListOptions {
        limit: Some(1),
        q: Some("rust"),
        ..Default::default()
    })?;
    assert!(page.has_more);
    assert_eq!(page.data[0].subject, "rust");
    if let Ok(capture_id) = std::env::var("SENDTERN_SDK_CAPTURE_ID") {
        let path = format!("/test/emails/{capture_id}");
        assert_eq!(
            client.request(ApiMethod::Get, &path, None, None)?["id"],
            capture_id
        );
        assert_eq!(
            client.download(&format!("{path}/attachments/0"))?,
            [0, 255, 10, 13]
        );
        let email = json!({"email": "rust+blocked@example.test"});
        assert_eq!(
            client.request(ApiMethod::Post, "/suppressions", Some(&email), None)?["email"],
            email["email"]
        );
        assert!(client
            .request(
                ApiMethod::Delete,
                "/suppressions/rust%2Bblocked%40example.test",
                None,
                None
            )?
            .is_null());
        assert!(matches!(
            client.download("/emails/%2e%2e/internal"),
            Err(Error::Configuration(_))
        ));
    }
    let mut changed = mail;
    changed["subject"] = json!("changed");
    assert!(matches!(
        client.send(&changed, key),
        Err(Error::Api {
            status: 409,
            code: Some(_),
            ..
        })
    ));
    Ok(())
}
