package sendtern

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/http"
	"net/http/httptest"
	"strings"
	"sync/atomic"
	"testing"
)

func TestEmailOperations(t *testing.T) {
	t.Parallel()

	const email = `{"object":"email","id":"mail_1","from":"sender@example.test","to":["recipient@example.test"],
		"cc":[],"bcc":[],"reply_to":[],"subject":"Test","created_at":"2026-01-02T03:04:05.000Z",
		"updated_at":"2026-01-02T03:04:05.000Z","last_event":"captured","mode":"sandbox","tags":[],
		"text":"Hello, 🌍","html":null,"error":null,"events":[{"kind":"captured","created_at":"2026-01-02T03:04:05.000Z","detail":null}],
		"new_api_field":true}`
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if got := r.Header.Get("Authorization"); got != "Bearer test-key" {
			t.Errorf("authorization = %q", got)
		}
		if got := r.Header.Get("Accept"); got != "application/json" {
			t.Errorf("accept = %q", got)
		}
		if r.Method == http.MethodPost {
			if got := r.Header.Get("Content-Type"); got != "application/json" {
				t.Errorf("content type = %q", got)
			}
			if got := r.Header.Get("Idempotency-Key"); got != "message-key" {
				t.Errorf("idempotency key = %q", got)
			}
		}
		switch r.Method + " " + r.URL.Path {
		case "POST /sandbox/emails", "POST /sandbox/test/emails":
			var message map[string]string
			if err := json.NewDecoder(r.Body).Decode(&message); err != nil || message["text"] != "Hello, 🌍" {
				t.Errorf("message = %v, err = %v", message, err)
			}
			_, _ = io.WriteString(w, `{"id":"mail_1"}`)
		case "POST /sandbox/emails/batch":
			var messages []map[string]string
			if err := json.NewDecoder(r.Body).Decode(&messages); err != nil || len(messages) != 2 {
				t.Errorf("batch = %v, err = %v", messages, err)
			}
			switch r.Header.Get("X-Batch-Validation") {
			case "":
				_, _ = io.WriteString(w, `{"data":[{"id":"mail_1"},{"id":"mail_2"}]}`)
			case "permissive":
				_, _ = io.WriteString(w, `{"data":[{"id":"mail_1"}],"errors":[{"index":1,"message":"invalid recipient"}]}`)
			default:
				t.Errorf("batch mode = %q", r.Header.Get("X-Batch-Validation"))
			}
		case "GET /sandbox/emails/mail_1":
			if r.Header.Get("Idempotency-Key") != "" || r.Header.Get("Content-Type") != "" {
				t.Errorf("unexpected GET headers: %v", r.Header)
			}
			_, _ = io.WriteString(w, email)
		default:
			t.Errorf("unexpected request: %s %s", r.Method, r.URL.Path)
			http.NotFound(w, r)
		}
	}))
	defer server.Close()

	client, err := New(" test-key ", server.URL+"/sandbox/")
	if err != nil {
		t.Fatal(err)
	}
	ctx := context.Background()
	message := map[string]string{"text": "Hello, 🌍"}
	messages := []map[string]string{message, message}
	if got, err := client.Send(ctx, message, "message-key"); err != nil || got.ID != "mail_1" {
		t.Fatalf("Send = %+v, %v", got, err)
	}
	if got, err := client.Capture(ctx, message, "message-key"); err != nil || got.ID != "mail_1" {
		t.Fatalf("Capture = %+v, %v", got, err)
	}
	if got, err := client.SendBatch(ctx, messages, "message-key"); err != nil || len(got.Data) != 2 {
		t.Fatalf("SendBatch = %+v, %v", got, err)
	}
	got, err := client.SendBatchPermissive(ctx, messages, "message-key")
	if err != nil || len(got.Data) != 1 || len(got.Errors) != 1 || got.Errors[0].Index != 1 {
		t.Fatalf("SendBatchPermissive = %+v, %v", got, err)
	}
	if raw, err := client.Get(ctx, "mail_1"); err != nil || raw["new_api_field"] != true {
		t.Fatalf("Get = %+v, %v", raw, err)
	}
	detail, err := client.GetEmail(ctx, "mail_1")
	if err != nil || detail.LastEvent != "captured" || detail.CreatedAt.Year() != 2026 ||
		detail.HTML != nil || len(detail.Events) != 1 || detail.Events[0].Detail != nil {
		t.Fatalf("GetEmail = %+v, %v", detail, err)
	}
}

func TestAPIErrorAndRedirect(t *testing.T) {
	t.Parallel()

	var redirected atomic.Bool
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		switch r.URL.Path {
		case "/emails":
			w.Header().Set("Location", "/unexpected")
			w.WriteHeader(http.StatusTemporaryRedirect)
		case "/emails/throttled":
			w.Header().Set("Retry-After", "30")
			w.WriteHeader(http.StatusTooManyRequests)
			_, _ = io.WriteString(w, `{"name":"rate_limit","message":"Slow down","statusCode":200}`)
		case "/emails/gateway":
			w.Header().Set("Retry-After", "Wed, 21 Oct 2026 07:28:00 GMT")
			w.WriteHeader(http.StatusBadGateway)
			_, _ = io.WriteString(w, strings.Repeat("<p>upstream unavailable</p>", errorBodyLimit))
		default:
			redirected.Store(true)
		}
	}))
	defer server.Close()
	client, err := New("secret-key", server.URL)
	if err != nil {
		t.Fatal(err)
	}
	for _, format := range []string{"%v", "%+v", "%#v"} {
		if got := fmt.Sprintf(format, client); strings.Contains(got, "secret-key") {
			t.Errorf("client formatting exposed credentials with %q", format)
		}
	}
	ctx := context.Background()
	_, err = client.Send(ctx, map[string]string{"subject": "Hello"}, "")
	var failure *APIError
	if !errors.As(err, &failure) || failure.Status != http.StatusTemporaryRedirect || redirected.Load() {
		t.Fatalf("redirect = %v, followed = %v", err, redirected.Load())
	}
	_, err = client.Get(ctx, "throttled")
	if !errors.As(err, &failure) || failure.Status != 429 || failure.Code != "rate_limit" ||
		failure.Message != "Slow down" || failure.RetryAfter != "30" {
		t.Fatalf("rate-limit error = %+v", failure)
	}
	_, err = client.Get(ctx, "gateway")
	if !errors.As(err, &failure) || failure.Status != 502 || failure.Code != "" ||
		failure.Message != "Sendtern request failed (HTTP 502)" || failure.RetryAfter != "Wed, 21 Oct 2026 07:28:00 GMT" {
		t.Fatalf("gateway error = %+v", failure)
	}
}

func TestInvalidSuccessResponses(t *testing.T) {
	t.Parallel()

	for _, body := range []string{
		"", `null`, `{}`, `{"id":""}`, `{"id":42}`, `{"id":"mail_1"}{}`,
		`{"id":"mail_1"}` + strings.Repeat(" ", responseLimit),
	} {
		server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
			_, _ = io.WriteString(w, body)
		}))
		client, err := New("test-key", server.URL)
		if err != nil {
			server.Close()
			t.Fatal(err)
		}
		result, err := client.Send(context.Background(), map[string]string{"subject": "Hello"}, "")
		server.Close()
		if err == nil || result.ID != "" {
			t.Errorf("accepted invalid success response of %d bytes", len(body))
		}
	}
}

func TestValidatesConfigurationAndRespectsContext(t *testing.T) {
	t.Parallel()

	for _, baseURL := range []string{
		"ftp://example.test", "https:example.test", "https://user@example.test",
		"https://example.test?", "https://example.test#", "https://example.test/#fragment",
	} {
		if _, err := New("test-key", baseURL); err == nil {
			t.Errorf("accepted base URL %q", baseURL)
		}
	}
	if _, err := New("key\ninvalid", ""); err == nil {
		t.Error("accepted API key with a line break")
	}
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		t.Errorf("unexpected request to %s", r.URL.Path)
	}))
	defer server.Close()
	client, err := New("test-key", server.URL)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := client.Get(context.Background(), "../emails"); err == nil {
		t.Error("accepted an invalid email ID")
	}
	if _, err := client.Send(context.Background(), map[string]string{}, "  "); err == nil {
		t.Error("accepted an idempotency key with only whitespace")
	}
	ctx, cancel := context.WithCancel(context.Background())
	cancel()
	if _, err := client.Get(ctx, "mail_1"); !errors.Is(err, context.Canceled) {
		t.Errorf("canceled request = %v", err)
	}
}
