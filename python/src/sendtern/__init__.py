"""Sendtern transactional email client."""

import json
import re
from collections.abc import Mapping, Sequence
from typing import Any, Literal, Optional
from urllib.error import HTTPError
from urllib.parse import quote, urlencode, urlsplit, urlunsplit
from urllib.request import HTTPRedirectHandler, Request, build_opener

from ._types import (
    BatchEmailMessage,
    BatchError,
    BatchResult,
    BatchValidation,
    CaptureEmailMessage,
    Email,
    EmailAttachment,
    EmailEvent,
    EmailId,
    EmailList,
    EmailSummary,
    EmailMessage,
    EmailStatus,
    EmailTag,
    EmailTemplate,
    Recipients,
)

__all__ = [
    "BatchEmailMessage", "BatchError", "BatchResult", "BatchValidation",
    "CaptureEmailMessage", "Email", "EmailAttachment", "EmailEvent", "EmailId",
    "EmailList", "EmailSummary", "EmailMessage", "EmailStatus", "EmailTag", "EmailTemplate", "Recipients",
    "Sendtern", "SendternError",
]

_EMAIL_ID = re.compile(r"[A-Za-z0-9_-]+")
_NATIVE_PATH = re.compile(r"/(?:emails|test/emails|receiving/emails|templates|suppressions|domains|api-keys|events)(?:/|$)")
_INVALID_PATH = re.compile(r"[^\x21-\x7e]|[#\\]|%(?![a-f0-9]{2})", re.IGNORECASE)
_UNSAFE_SEGMENT = re.compile(r"//|(?:^|/)\.{1,2}(?:/|$)|%(?:2e|2f|5c)", re.IGNORECASE)
_API_KEY = re.compile(r"[!-~]+")
_IDEMPOTENCY_KEY = re.compile(r"[\x20-\x7e\x80-\xff]{1,256}")


def _validate_path(path: str) -> None:
    if not isinstance(path, str) or _INVALID_PATH.search(path):
        raise ValueError("Expected a Sendtern API path with encoded query parameters")
    pathname = path.split("?", 1)[0]
    if not _NATIVE_PATH.match(pathname) or _UNSAFE_SEGMENT.search(pathname):
        raise ValueError("Expected a native Sendtern API path")


def _normalize_base_url(base_url: str) -> str:
    message = (
        "Sendtern base URL must be an absolute HTTP or HTTPS URL "
        "without credentials, query, or fragment"
    )
    if not isinstance(base_url, str) or any(
        character.isspace() or ord(character) < 32 or character in "\\?#" for character in base_url
    ):
        raise ValueError(message)
    try:
        url = urlsplit(base_url)
        if url.scheme not in ("http", "https") or not url.hostname or url.username is not None:
            raise ValueError(message)
        hostname = url.hostname
        host = f"[{hostname}]" if ":" in hostname else hostname.encode("idna").decode("ascii")
        port = url.port
        authority = host if port is None else f"{host}:{port}"
        path = quote(url.path.rstrip("/"), safe="/%:@!$&'()*+,;=-._~")
        return urlunsplit((url.scheme, authority, path, "", ""))
    except ValueError:
        raise ValueError(message) from None


def _first_string(*values: object) -> Optional[str]:
    return next((value for value in values if isinstance(value, str) and value), None)


class SendternError(Exception):
    """A non-2xx response from the Sendtern API."""

    def __init__(self, status: int, body: object, retry_after: Optional[str] = None) -> None:
        details = body if isinstance(body, dict) else {}
        nested = details.get("error")
        if not isinstance(nested, dict):
            nested = {}
        message = _first_string(details.get("message"), nested.get("message"))
        super().__init__(message or f"Sendtern request failed (HTTP {status})")
        self.status = status
        self.code = _first_string(details.get("name"), nested.get("code"))
        self.retry_after = retry_after
        self.body = body


class _NoRedirect(HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


class Sendtern:
    """Synchronous client for Sendtern's transactional email API."""

    def __init__(
        self, api_key: str, *, base_url: str = "https://sendtern.com", timeout: float = 10
    ) -> None:
        key = api_key.strip() if isinstance(api_key, str) else ""
        if not _API_KEY.fullmatch(key):
            raise ValueError("A valid Sendtern API key is required")
        if (
            isinstance(timeout, bool)
            or not isinstance(timeout, (int, float))
            or not 0 < timeout < float("inf")
        ):
            raise ValueError("timeout must be a finite positive number of seconds")
        self._api_key = key
        self._base_url = _normalize_base_url(base_url)
        self._timeout = timeout
        self._opener = build_opener(_NoRedirect())
        self.emails = _Emails(self)

    def request(
        self,
        method: Literal["GET", "POST", "PATCH", "DELETE"],
        path: str,
        body: object = None,
        *,
        idempotency_key: Optional[str] = None,
    ) -> Any:
        """Call a documented native JSON endpoint. HTTP 204 returns None."""
        if method not in ("GET", "POST", "PATCH", "DELETE"):
            raise ValueError("Unsupported Sendtern HTTP method")
        _validate_path(path)
        writes = method in ("POST", "PATCH")
        if body is not None and not writes:
            raise ValueError("A request body requires POST or PATCH")
        return self._request(method, path, {} if body is None and writes else body,
                             idempotency_key=idempotency_key)

    def download(self, path: str) -> bytes:
        """Download a documented native binary endpoint."""
        _validate_path(path)
        return self._request("GET", path, binary=True)

    def _request(
        self,
        method: str,
        path: str,
        payload: object = None,
        *,
        idempotency_key: Optional[str] = None,
        batch_validation: Optional[BatchValidation] = None,
        binary: bool = False,
    ) -> Any:
        headers = {"Authorization": f"Bearer {self._api_key}",
                   "Accept": "application/octet-stream" if binary else "application/json"}
        data = None
        if method in ("POST", "PATCH"):
            data = json.dumps(payload, allow_nan=False).encode("utf-8")
            headers["Content-Type"] = "application/json"
        if idempotency_key is not None:
            if (
                not isinstance(idempotency_key, str)
                or not _IDEMPOTENCY_KEY.fullmatch(idempotency_key)
                or idempotency_key != idempotency_key.strip()
            ):
                raise ValueError(
                    "idempotency_key must contain 1 to 256 HTTP header characters without surrounding whitespace"
                )
            headers["Idempotency-Key"] = idempotency_key
        if batch_validation is not None:
            if batch_validation not in ("strict", "permissive"):
                raise ValueError("batch_validation must be strict or permissive")
            headers["X-Batch-Validation"] = batch_validation
        request = Request(self._base_url + path, data=data, headers=headers, method=method)
        try:
            with self._opener.open(request, timeout=self._timeout) as response:
                if response.status == 204 and not binary:
                    return None
                limit = 8 * 1024 * 1024
                data = response.read(limit + 1)
                if len(data) > limit:
                    raise ValueError("Sendtern response exceeded the size limit")
                return data if binary else json.loads(data)
        except HTTPError as error:
            with error:
                try:
                    body = json.loads(error.read(64 * 1024 + 1))
                except (ValueError, RecursionError):
                    body = None
                raise SendternError(error.code, body, error.headers.get("Retry-After")) from error


class _Emails:
    def __init__(self, client: Sendtern) -> None:
        self._client = client

    def send(
        self, message: Mapping[str, object], *, idempotency_key: Optional[str] = None
    ) -> EmailId:
        """Queue one email and return its ID."""
        return self._client._request(
            "POST", "/emails", dict(message), idempotency_key=idempotency_key
        )

    def send_batch(
        self,
        messages: Sequence[Mapping[str, object]],
        *,
        idempotency_key: Optional[str] = None,
        batch_validation: Optional[BatchValidation] = None,
    ) -> BatchResult:
        """Queue a batch of up to 100 emails and return the accepted IDs."""
        return self._client._request(
            "POST", "/emails/batch", [dict(message) for message in messages],
            idempotency_key=idempotency_key,
            batch_validation=batch_validation,
        )

    def list(
        self, *, limit: Optional[int] = None, after: Optional[str] = None,
        q: Optional[str] = None, status: Optional[EmailStatus] = None,
    ) -> EmailList:
        """List email summaries with a full-access key."""
        query = urlencode({name: value for name, value in
                           {"limit": limit, "after": after, "q": q, "status": status}.items()
                           if value is not None})
        return self._client._request("GET", "/emails" + ("?" + query if query else ""))

    def get(self, email_id: str) -> Email:
        """Fetch an email and its delivery events using a full-access API key."""
        if not isinstance(email_id, str) or not _EMAIL_ID.fullmatch(email_id):
            raise ValueError("Invalid email ID")
        return self._client._request("GET", f"/emails/{email_id}")

    def capture(
        self, message: Mapping[str, object], *, idempotency_key: Optional[str] = None
    ) -> EmailId:
        """Capture an email in Email Playground without sending it."""
        return self._client._request(
            "POST", "/test/emails", dict(message), idempotency_key=idempotency_key
        )
