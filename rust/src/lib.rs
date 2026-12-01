//! Blocking client for the Sendtern transactional email API.
//!
//! Create one [Client] and reuse it across requests. If you use an async runtime,
//! construct, use, and drop the blocking client on a blocking thread.

use reqwest::blocking::{Client as HttpClient, Response};
use reqwest::{header, redirect, Method, Url};
use serde::{de::DeserializeOwned, Deserialize, Deserializer, Serialize};
use serde_json::Value;
use std::{
    error, fmt,
    io::{self, Read},
    time::{Duration, Instant},
};

const DEFAULT_BASE_URL: &str = "https://sendtern.com";
const HTTP_TIMEOUT: Duration = Duration::from_secs(10);
const RESPONSE_LIMIT: u64 = 8 << 20;
const ERROR_BODY_LIMIT: u64 = 64 << 10;

/// Reusable client with a shared connection pool.
#[derive(Clone)]
pub struct Client {
    authorization: header::HeaderValue,
    base_url: String,
    http: HttpClient,
}

/// HTTP method for a documented native JSON endpoint.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum ApiMethod {
    Get,
    Post,
    Patch,
    Delete,
}

/// Filters for a page of sent emails. Omit fields to use server defaults.
#[derive(Debug, Default, Serialize)]
pub struct ListOptions<'a> {
    #[serde(skip_serializing_if = "Option::is_none")]
    pub limit: Option<u32>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub after: Option<&'a str>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub q: Option<&'a str>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub status: Option<&'a str>,
}

/// A page of email summaries. Retrieve the full timeline with [Client::get_email].
#[derive(Debug, Deserialize)]
pub struct EmailList {
    pub object: String,
    pub data: Vec<EmailSummary>,
    pub has_more: bool,
}

/// Identifier returned for an accepted email or Email Playground capture.
#[derive(Clone, Debug, Deserialize, PartialEq, Eq)]
pub struct EmailId {
    #[serde(deserialize_with = "nonempty_email_id")]
    pub id: String,
}

/// Accepted email IDs from a strict batch.
#[derive(Clone, Debug, Deserialize, PartialEq, Eq)]
pub struct BatchResult {
    pub data: Vec<EmailId>,
}

/// Validation failure for one message in a permissive batch.
#[derive(Clone, Debug, Deserialize, PartialEq, Eq)]
pub struct BatchValidationError {
    /// Zero-based position of the rejected message in the input array.
    pub index: usize,
    pub message: String,
}

/// Accepted email IDs and per-message validation errors.
#[derive(Clone, Debug, Deserialize, PartialEq, Eq)]
pub struct PermissiveBatchResult {
    pub data: Vec<EmailId>,
    #[serde(default)]
    pub errors: Vec<BatchValidationError>,
}

/// An email and its delivery timeline. Timestamps are RFC 3339 strings.
#[derive(Clone, Debug, Deserialize, PartialEq, Eq)]
pub struct Email {
    pub object: String,
    #[serde(deserialize_with = "nonempty_email_id")]
    pub id: String,
    pub from: String,
    pub to: Vec<String>,
    pub cc: Vec<String>,
    pub bcc: Vec<String>,
    pub reply_to: Vec<String>,
    pub subject: String,
    pub created_at: String,
    pub updated_at: String,
    pub last_event: String,
    pub mode: String,
    pub tags: Vec<EmailTag>,
    pub text: Option<String>,
    pub html: Option<String>,
    pub error: Option<String>,
    pub events: Vec<EmailEvent>,
}

/// Email metadata returned by list operations.
#[derive(Debug, Deserialize)]
pub struct EmailSummary {
    pub object: String,
    pub id: String,
    pub from: String,
    pub to: Vec<String>,
    pub cc: Vec<String>,
    pub bcc: Vec<String>,
    pub reply_to: Vec<String>,
    pub subject: String,
    pub created_at: String,
    pub updated_at: String,
    pub last_event: String,
    pub mode: String,
    pub tags: Vec<EmailTag>,
}

/// Tag attached to an email.
#[derive(Clone, Debug, Deserialize, PartialEq, Eq)]
pub struct EmailTag {
    pub name: String,
    pub value: String,
}

/// A delivery event in chronological order.
#[derive(Clone, Debug, Deserialize, PartialEq, Eq)]
pub struct EmailEvent {
    pub kind: String,
    pub created_at: String,
    pub detail: Option<String>,
}

/// An SDK, transport, or API failure.
#[derive(Debug)]
pub enum Error {
    Configuration(&'static str),
    Transport(reqwest::Error),
    ReadResponse(io::Error),
    DecodeResponse(serde_json::Error),
    InvalidResponse(&'static str),
    Api {
        status: u16,
        code: Option<String>,
        message: String,
        /// The original `Retry-After` header, when supplied.
        retry_after: Option<String>,
    },
}

impl fmt::Display for Error {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::Configuration(message) | Self::InvalidResponse(message) => f.write_str(message),
            Self::Transport(error) => write!(f, "{error}"),
            Self::ReadResponse(error) => write!(f, "read Sendtern response: {error}"),
            Self::DecodeResponse(error) => write!(f, "decode Sendtern response: {error}"),
            Self::Api { message, .. } => f.write_str(message),
        }
    }
}

impl error::Error for Error {
    fn source(&self) -> Option<&(dyn error::Error + 'static)> {
        match self {
            Self::Transport(error) => Some(error),
            Self::ReadResponse(error) => Some(error),
            Self::DecodeResponse(error) => Some(error),
            _ => None,
        }
    }
}

impl From<reqwest::Error> for Error {
    fn from(error: reqwest::Error) -> Self {
        Self::Transport(error)
    }
}

impl Client {
    /// Creates a client for `https://sendtern.com`.
    pub fn new(api_key: impl AsRef<str>) -> Result<Self, Error> {
        Self::with_base_url(api_key, DEFAULT_BASE_URL)
    }

    /// Creates a client for a custom API URL with a 10-second network I/O timeout.
    /// HTTP redirects are returned as API errors.
    pub fn with_base_url(api_key: impl AsRef<str>, base_url: &str) -> Result<Self, Error> {
        let key = api_key.as_ref().trim();
        if key.is_empty() {
            return Err(Error::Configuration("a Sendtern API key is required"));
        }
        if !key.bytes().all(|byte| byte.is_ascii_graphic()) {
            return Err(Error::Configuration("invalid Sendtern API key"));
        }
        let mut authorization = header::HeaderValue::from_str(&format!("Bearer {key}"))
            .map_err(|_| Error::Configuration("invalid Sendtern API key"))?;
        authorization.set_sensitive(true);

        let invalid_url = Error::Configuration("invalid Sendtern base URL");
        let Some((scheme, authority)) = base_url.split_once("://") else {
            return Err(invalid_url);
        };
        if !(scheme.eq_ignore_ascii_case("http") || scheme.eq_ignore_ascii_case("https"))
            || authority.is_empty()
            || authority.starts_with('/')
            || authority.contains('\\')
            || base_url.chars().any(char::is_control)
        {
            return Err(invalid_url);
        }
        let url = Url::parse(base_url).map_err(|_| invalid_url)?;
        if url.host_str().is_none()
            || !url.username().is_empty()
            || url.password().is_some()
            || url.query().is_some()
            || url.fragment().is_some()
        {
            return Err(Error::Configuration("invalid Sendtern base URL"));
        }
        // The URL parser removes empty userinfo, so inspect the supplied authority as well.
        if authority
            .split('/')
            .next()
            .is_some_and(|host| host.contains('@'))
        {
            return Err(Error::Configuration("invalid Sendtern base URL"));
        }
        let http = HttpClient::builder()
            .timeout(HTTP_TIMEOUT)
            .redirect(redirect::Policy::none())
            .build()?;
        Ok(Self {
            authorization,
            base_url: url.as_str().trim_end_matches('/').into(),
            http,
        })
    }

    /// Submits a serializable message for asynchronous delivery.
    /// Reuse the key and unchanged message when retrying a logical email.
    pub fn send(
        &self,
        message: &(impl Serialize + ?Sized),
        key: Option<&str>,
    ) -> Result<EmailId, Error> {
        self.request_json(Method::POST, "/emails", Some(message), key, None)
    }

    /// Submits 1 to 100 messages in strict mode.
    pub fn send_batch(
        &self,
        messages: &[impl Serialize],
        key: Option<&str>,
    ) -> Result<BatchResult, Error> {
        self.request_json(Method::POST, "/emails/batch", Some(messages), key, None)
    }

    /// Submits 1 to 100 messages and returns individual validation failures.
    /// If all messages are invalid or the request fails, it returns an API error.
    pub fn send_batch_permissive(
        &self,
        messages: &[impl Serialize],
        key: Option<&str>,
    ) -> Result<PermissiveBatchResult, Error> {
        self.request_json(
            Method::POST,
            "/emails/batch",
            Some(messages),
            key,
            Some("permissive"),
        )
    }

    /// Retrieves an email and its delivery timeline as a JSON object.
    pub fn get(&self, id: &str) -> Result<Value, Error> {
        let result: Value = self.get_response(id)?;
        if result["id"].as_str().is_some_and(|id| !id.is_empty()) {
            Ok(result)
        } else {
            Err(Error::InvalidResponse(
                "invalid Sendtern response: missing email ID",
            ))
        }
    }

    /// Retrieves an email and its delivery timeline as typed fields.
    pub fn get_email(&self, id: &str) -> Result<Email, Error> {
        self.get_response(id)
    }

    /// Stores a serializable message in Email Playground without sending it.
    pub fn capture(
        &self,
        message: &(impl Serialize + ?Sized),
        key: Option<&str>,
    ) -> Result<EmailId, Error> {
        self.request_json(Method::POST, "/test/emails", Some(message), key, None)
    }

    fn get_response<R: DeserializeOwned>(&self, id: &str) -> Result<R, Error> {
        if id.is_empty()
            || !id
                .bytes()
                .all(|byte| byte.is_ascii_alphanumeric() || matches!(byte, b'-' | b'_'))
        {
            return Err(Error::Configuration("invalid email ID"));
        }
        self.request_json::<(), _>(Method::GET, &format!("/emails/{id}"), None, None, None)
    }

    /// Calls a documented native JSON endpoint. HTTP 204 returns JSON null.
    pub fn request(
        &self,
        method: ApiMethod,
        path: &str,
        body: Option<&Value>,
        key: Option<&str>,
    ) -> Result<Value, Error> {
        validate_native_path(path)?;
        let method = match method {
            ApiMethod::Get => Method::GET,
            ApiMethod::Post => Method::POST,
            ApiMethod::Patch => Method::PATCH,
            ApiMethod::Delete => Method::DELETE,
        };
        let writes = method == Method::POST || method == Method::PATCH;
        if !writes && body.is_some() {
            return Err(Error::Configuration(
                "a request body requires POST or PATCH",
            ));
        }
        let empty = serde_json::json!({});
        let body = if writes {
            Some(body.unwrap_or(&empty))
        } else {
            None
        };
        let response = self.exchange(method, path, body, key, None, "application/json")?;
        match response {
            Some(data) => serde_json::from_slice(&data).map_err(Error::DecodeResponse),
            None => Ok(Value::Null),
        }
    }

    /// Downloads the original bytes from a documented native binary endpoint.
    pub fn download(&self, path: &str) -> Result<Vec<u8>, Error> {
        validate_native_path(path)?;
        Ok(self
            .exchange::<()>(
                Method::GET,
                path,
                None,
                None,
                None,
                "application/octet-stream",
            )?
            .unwrap_or_default())
    }

    /// Lists sent email summaries using a full-access key.
    pub fn list(&self, options: &ListOptions<'_>) -> Result<EmailList, Error> {
        let mut url = Url::parse("https://sendtern.com/emails").expect("constant URL");
        {
            let mut query = url.query_pairs_mut();
            if let Some(limit) = options.limit {
                query.append_pair("limit", &limit.to_string());
            }
            for (key, value) in [
                ("after", options.after),
                ("q", options.q),
                ("status", options.status),
            ] {
                if let Some(value) = value {
                    query.append_pair(key, value);
                }
            }
        }
        let path = url
            .query()
            .filter(|query| !query.is_empty())
            .map_or_else(|| "/emails".to_string(), |query| format!("/emails?{query}"));
        self.request_json::<(), _>(Method::GET, &path, None, None, None)
    }

    fn request_json<P: Serialize + ?Sized, R: DeserializeOwned>(
        &self,
        method: Method,
        path: &str,
        payload: Option<&P>,
        key: Option<&str>,
        batch_mode: Option<&str>,
    ) -> Result<R, Error> {
        let data = self.exchange(method, path, payload, key, batch_mode, "application/json")?;
        serde_json::from_slice(&data.unwrap_or_default()).map_err(Error::DecodeResponse)
    }

    fn exchange<P: Serialize + ?Sized>(
        &self,
        method: Method,
        path: &str,
        payload: Option<&P>,
        key: Option<&str>,
        batch_mode: Option<&str>,
        accept: &str,
    ) -> Result<Option<Vec<u8>>, Error> {
        let mut request = self
            .http
            .request(method, format!("{}{path}", self.base_url))
            .header(header::AUTHORIZATION, self.authorization.clone())
            .header(header::ACCEPT, accept);
        if let Some(value) = payload {
            request = request.json(value);
        }
        if let Some(value) = key.filter(|key| !key.is_empty()) {
            if value.trim().is_empty() {
                return Err(Error::Configuration("invalid Sendtern idempotency key"));
            }
            let value = header::HeaderValue::from_str(value)
                .map_err(|_| Error::Configuration("invalid Sendtern idempotency key"))?;
            request = request.header("Idempotency-Key", value);
        }
        if let Some(mode) = batch_mode {
            request = request.header("X-Batch-Validation", mode);
        }
        let started = Instant::now();
        let response = request.send()?;
        if !response.status().is_success() {
            return Err(read_api_error(response, started));
        }

        if response.status() == reqwest::StatusCode::NO_CONTENT {
            return Ok(None);
        }
        let data = read_limited(response, RESPONSE_LIMIT, started).map_err(Error::ReadResponse)?;
        if data.len() as u64 > RESPONSE_LIMIT {
            return Err(Error::InvalidResponse("Sendtern response exceeds 8 MiB"));
        }
        Ok(Some(data))
    }
}

fn validate_native_path(path: &str) -> Result<(), Error> {
    const ROOTS: [&str; 8] = [
        "/emails",
        "/test/emails",
        "/receiving/emails",
        "/templates",
        "/suppressions",
        "/domains",
        "/api-keys",
        "/events",
    ];
    let pathname = path.split('?').next().unwrap_or_default();
    let lower = pathname.to_ascii_lowercase();
    if !ROOTS.iter().any(|root| {
        pathname == *root
            || pathname
                .strip_prefix(root)
                .is_some_and(|suffix| suffix.starts_with('/'))
    }) || pathname.contains("//")
        || pathname.split('/').any(|part| matches!(part, "." | ".."))
        || ["%2e", "%2f", "%5c"]
            .iter()
            .any(|escaped| lower.contains(escaped))
        || path
            .bytes()
            .any(|byte| !(0x21..=0x7e).contains(&byte) || matches!(byte, b'#' | b'\\'))
        || path.match_indices('%').any(|(index, _)| {
            !path
                .as_bytes()
                .get(index + 1..index + 3)
                .is_some_and(|pair| pair.iter().all(u8::is_ascii_hexdigit))
        })
    {
        return Err(Error::Configuration(
            "expected a native Sendtern API path with encoded query parameters",
        ));
    }
    Ok(())
}

fn nonempty_email_id<'de, D: Deserializer<'de>>(deserializer: D) -> Result<String, D::Error> {
    let id = String::deserialize(deserializer)?;
    if id.is_empty() {
        return Err(serde::de::Error::custom("missing email ID"));
    }
    Ok(id)
}

fn read_limited(response: Response, limit: u64, started: Instant) -> io::Result<Vec<u8>> {
    let mut response = response.take(limit + 1);
    let mut data = Vec::new();
    let mut buffer = [0; 8 * 1024];
    loop {
        let count = response.read(&mut buffer)?;
        // reqwest applies its blocking timeout per read. Check elapsed time so a response
        // that continuously sends small chunks cannot keep the request open indefinitely.
        if started.elapsed() >= HTTP_TIMEOUT {
            return Err(io::Error::new(
                io::ErrorKind::TimedOut,
                "HTTP deadline elapsed",
            ));
        }
        if count == 0 {
            return Ok(data);
        }
        data.extend_from_slice(&buffer[..count]);
    }
}

fn read_api_error(response: Response, started: Instant) -> Error {
    let status = response.status().as_u16();
    let retry_after = response
        .headers()
        .get(header::RETRY_AFTER)
        .and_then(|value| value.to_str().ok())
        .map(str::to_owned);
    let body = read_limited(response, ERROR_BODY_LIMIT, started)
        .ok()
        .filter(|data| data.len() as u64 <= ERROR_BODY_LIMIT)
        .and_then(|data| serde_json::from_slice::<Value>(&data).ok())
        .unwrap_or(Value::Null);
    let code = body["name"].as_str().map(str::to_owned);
    let message = body["message"]
        .as_str()
        .filter(|message| !message.trim().is_empty())
        .map(str::to_owned)
        .unwrap_or_else(|| format!("Sendtern request failed (HTTP {status})"));
    Error::Api {
        status,
        code,
        message,
        retry_after,
    }
}
