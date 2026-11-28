import json
import threading
import unittest
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

from sendtern import Sendtern, SendternError


MESSAGE = {"from": "sender@example.test", "to": "user@example.test", "subject": "Hello", "text": "Hello, 🌍"}


class _Handler(BaseHTTPRequestHandler):
    def log_message(self, message_format, *args):
        pass

    def do_GET(self):
        self._handle()

    def do_POST(self):
        self._handle()

    def _handle(self):
        data = self.rfile.read(int(self.headers.get("Content-Length", "0")))
        self.server.requests.append((self.command, self.path, self.headers, json.loads(data) if data else None))
        headers = {}
        status = 200
        body = {"id": "ok"}
        if self.path == "/api/emails/ok":
            body = {"id": "ok", "last_event": "captured", "events": [{"kind": "queued", "detail": None}]}
        elif self.path == "/api/emails/batch":
            body = {"data": [{"id": "ok"}]}
            if self.headers.get("X-Batch-Validation") == "permissive":
                body["errors"] = [{"index": 1, "message": "Invalid email"}]
        elif self.path == "/api/emails/limit":
            status, body = 429, {"name": "rate_limit", "message": "Retry later"}
            headers["Retry-After"] = "10"
        elif self.path == "/api/emails/malformed":
            status, body = 502, b"Bad Gateway"
        elif self.path == "/api/emails/provider":
            status, body = 502, {"error": "Bad Gateway", "message": {"unexpected": True}}
        elif self.path == "/api/emails/redirect":
            status, body = 307, b""
            headers["Location"] = "/destination"

        self.send_response(status)
        for name, value in headers.items():
            self.send_header(name, value)
        self.end_headers()
        self.wfile.write(body if isinstance(body, bytes) else json.dumps(body).encode())


class ClientTests(unittest.TestCase):
    def setUp(self):
        self.server = ThreadingHTTPServer(("127.0.0.1", 0), _Handler)
        self.server.requests = []
        worker = threading.Thread(target=self.server.serve_forever, kwargs={"poll_interval": 0.01}, daemon=True)
        worker.start()
        self.addCleanup(self.server.server_close)
        self.addCleanup(worker.join)
        self.addCleanup(self.server.shutdown)
        base_url = f"http://127.0.0.1:{self.server.server_port}/api/"
        self.client = Sendtern(" test-key\n", base_url=base_url)

    def test_native_routes_and_headers(self):
        self.assertEqual(self.client.emails.send(MESSAGE, idempotency_key="send-1"), {"id": "ok"})
        result = self.client.emails.send_batch(
            [MESSAGE, MESSAGE], idempotency_key="batch-1", batch_validation="permissive"
        )
        self.assertEqual(result, {"data": [{"id": "ok"}], "errors": [{"index": 1, "message": "Invalid email"}]})
        self.assertEqual(self.client.emails.get("ok")["last_event"], "captured")
        capture = dict(MESSAGE, headers={"X-Reference": "capture"}, attachments=[{"filename": "test.txt", "content": "SGk="}])
        self.assertEqual(self.client.emails.capture(capture), {"id": "ok"})

        send, batch, lookup, test_capture = self.server.requests
        self.assertEqual(send[:2], ("POST", "/api/emails"))
        self.assertEqual(send[2]["Authorization"], "Bearer test-key")
        self.assertEqual(send[2]["Content-Type"], "application/json")
        self.assertEqual(send[2]["Idempotency-Key"], "send-1")
        self.assertEqual(send[3], MESSAGE)
        self.assertEqual(batch[2]["Idempotency-Key"], "batch-1")
        self.assertEqual(batch[2]["X-Batch-Validation"], "permissive")
        self.assertEqual(lookup[:2], ("GET", "/api/emails/ok"))
        self.assertIsNone(lookup[2].get("Content-Type"))
        self.assertEqual(test_capture[1], "/api/test/emails")
        self.assertEqual(test_capture[3], capture)
        self.assertEqual(self.client.emails.send_batch([MESSAGE]), {"data": [{"id": "ok"}]})
        self.assertIsNone(self.server.requests[-1][2].get("X-Batch-Validation"))

    def test_preserves_http_error_and_declines_redirect(self):
        with self.assertRaises(SendternError) as raised:
            self.client.emails.get("limit")
        error = raised.exception
        self.assertEqual((error.status, error.code, error.retry_after), (429, "rate_limit", "10"))
        self.assertEqual(error.body["message"], "Retry later")

        for email_id in ("malformed", "provider"):
            with self.subTest(email_id=email_id), self.assertRaisesRegex(SendternError, "HTTP 502") as raised:
                self.client.emails.get(email_id)
            self.assertIsNone(raised.exception.code)

        with self.assertRaises(SendternError) as raised:
            self.client.emails.get("redirect")
        self.assertEqual(raised.exception.status, 307)
        self.assertNotIn("/destination", [request[1] for request in self.server.requests])

    def test_rejects_invalid_request_inputs_before_sending(self):
        with self.assertRaisesRegex(ValueError, "idempotency_key"):
            self.client.emails.send(MESSAGE, idempotency_key="")
        with self.assertRaisesRegex(ValueError, "batch_validation"):
            self.client.emails.send_batch([MESSAGE], batch_validation="")
        with self.assertRaisesRegex(ValueError, "Invalid email ID"):
            self.client.emails.get("ok\n")
        self.assertEqual(self.server.requests, [])

    def test_validates_configuration(self):
        for base_url in ("https:example.test", "https://@example.test", "https://example.test?", "https://example.test/#"):
            with self.subTest(base_url=base_url), self.assertRaisesRegex(ValueError, "base URL"):
                Sendtern("key", base_url=base_url)
        with self.assertRaisesRegex(ValueError, "API key"):
            Sendtern("key\r\nextra")
        with self.assertRaisesRegex(ValueError, "timeout"):
            Sendtern("key", timeout=float("nan"))


if __name__ == "__main__":
    unittest.main()
