import os
from sendtern import Sendtern, SendternError

client = Sendtern(os.environ["SENDTERN_API_KEY"], base_url=os.environ["SENDTERN_BASE_URL"])
mail = {"from": "sandbox@sendtern.test", "to": "demo@example.test", "subject": "python", "text": "Hello, 🌍"}
key = "sdk-python-send"
first = client.emails.send(mail, idempotency_key=key)
assert first["id"]
assert client.emails.send(mail, idempotency_key=key) == first
lookup = client.emails.get(first["id"])
assert lookup["subject"] == mail["subject"]
assert lookup["last_event"] == "queued"
assert len(client.emails.send_batch([mail, mail], idempotency_key="sdk-python-batch")["data"]) == 2
mixed = [mail, dict(mail, to="invalid")]
try:
    client.emails.send_batch(mixed, idempotency_key="sdk-python-strict")
except SendternError as error:
    assert error.status == 422
else:
    raise AssertionError("strict batch accepted an invalid row")
partial_opts = {"idempotency_key": "sdk-python-permissive", "batch_validation": "permissive"}
partial = client.emails.send_batch(mixed, **partial_opts)
assert len(partial["data"]) == 1 and [err["index"] for err in partial["errors"]] == [1]
assert client.emails.send_batch(mixed, **partial_opts) == partial
assert client.emails.capture(mail, idempotency_key="sdk-python-capture")["id"]
try:
    client.emails.send(dict(mail, subject="changed"), idempotency_key=key)
except SendternError as error:
    assert error.status == 409 and error.code
else:
    raise AssertionError("expected an idempotency conflict")
