// Package sendtern calls the Sendtern transactional email API.
package sendtern

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/http"
	"net/url"
	"regexp"
	"strings"
	"time"
)

const (
	defaultBaseURL = "https://sendtern.com"
	responseLimit  = 8 << 20
	errorBodyLimit = 64 << 10
)

// Client is safe for concurrent use. Create one with New and reuse it.
type Client struct {
	baseURL string
	key     string
	http    *http.Client
}

// String returns a description without client configuration or credentials.
func (Client) String() string { return "sendtern.Client" }

// GoString returns a description without client configuration or credentials.
func (Client) GoString() string { return "sendtern.Client{}" }

// EmailID identifies an accepted email or Email Playground capture.
type EmailID struct {
	ID string `json:"id"`
}

// BatchResult contains the IDs accepted by SendBatch.
type BatchResult struct {
	Data []EmailID `json:"data"`
}

// BatchValidationError identifies a rejected message by its zero-based input index.
type BatchValidationError struct {
	Index   int    `json:"index"`
	Message string `json:"message"`
}

// PermissiveBatchResult includes the accepted IDs and per-message validation errors.
type PermissiveBatchResult struct {
	Data   []EmailID              `json:"data"`
	Errors []BatchValidationError `json:"errors,omitempty"`
}

// Email is the email and delivery timeline returned by GetEmail.
type Email struct {
	Object    string       `json:"object"`
	ID        string       `json:"id"`
	From      string       `json:"from"`
	To        []string     `json:"to"`
	CC        []string     `json:"cc"`
	BCC       []string     `json:"bcc"`
	ReplyTo   []string     `json:"reply_to"`
	Subject   string       `json:"subject"`
	CreatedAt time.Time    `json:"created_at"`
	UpdatedAt time.Time    `json:"updated_at"`
	LastEvent string       `json:"last_event"`
	Mode      string       `json:"mode"`
	Tags      []EmailTag   `json:"tags"`
	Text      *string      `json:"text"`
	HTML      *string      `json:"html"`
	Error     *string      `json:"error"`
	Events    []EmailEvent `json:"events"`
}

// EmailTag is a name and value attached to a message.
type EmailTag struct {
	Name  string `json:"name"`
	Value string `json:"value"`
}

// EmailEvent represents a delivery event in the email timeline.
type EmailEvent struct {
	Kind      string    `json:"kind"`
	CreatedAt time.Time `json:"created_at"`
	Detail    *string   `json:"detail"`
}

// APIError describes an HTTP response outside the 2xx status range.
// RetryAfter preserves the original header value when one was supplied.
type APIError struct {
	Status     int
	Code       string
	Message    string
	RetryAfter string
}

func (e *APIError) Error() string { return e.Message }

// New creates a client for baseURL. An empty baseURL uses https://sendtern.com.
// Requests have a 10-second timeout and the client does not follow redirects.
func New(apiKey, baseURL string) (*Client, error) {
	apiKey = strings.TrimSpace(apiKey)
	if apiKey == "" {
		return nil, errors.New("a Sendtern API key is required")
	}
	for i := 0; i < len(apiKey); i++ {
		b := apiKey[i]
		if b < 0x21 || b > 0x7e {
			return nil, errors.New("invalid Sendtern API key")
		}
	}
	if baseURL == "" {
		baseURL = defaultBaseURL
	}
	u, err := url.Parse(baseURL)
	if err != nil || (u.Scheme != "http" && u.Scheme != "https") || u.Hostname() == "" ||
		u.User != nil || u.ForceQuery || u.RawQuery != "" || strings.Contains(baseURL, "#") {
		return nil, errors.New("invalid Sendtern base URL")
	}
	return &Client{
		baseURL: strings.TrimRight(u.String(), "/"),
		key:     apiKey,
		http: &http.Client{
			Timeout:       10 * time.Second,
			CheckRedirect: func(*http.Request, []*http.Request) error { return http.ErrUseLastResponse },
		},
	}, nil
}

// Send submits a JSON-encodable message for asynchronous delivery.
// Pass the same idempotency key and payload for each retry of a logical email.
func (c *Client) Send(ctx context.Context, message any, idempotencyKey string) (EmailID, error) {
	return c.send(ctx, "/emails", message, idempotencyKey)
}

// Capture stores a JSON-encodable message in Email Playground without sending it.
func (c *Client) Capture(ctx context.Context, message any, idempotencyKey string) (EmailID, error) {
	return c.send(ctx, "/test/emails", message, idempotencyKey)
}

func (c *Client) send(ctx context.Context, path string, message any, key string) (EmailID, error) {
	var result EmailID
	if err := c.request(ctx, http.MethodPost, path, message, key, "", &result); err != nil {
		return EmailID{}, err
	}
	if result.ID == "" {
		return EmailID{}, errors.New("invalid Sendtern response: missing email ID")
	}
	return result, nil
}

// SendBatch submits an array of 1 to 100 JSON-encodable messages in strict mode.
func (c *Client) SendBatch(ctx context.Context, messages any, idempotencyKey string) (BatchResult, error) {
	result, err := c.sendBatch(ctx, messages, idempotencyKey, "")
	return BatchResult{Data: result.Data}, err
}

// SendBatchPermissive submits 1 to 100 messages and reports individual validation failures.
// If all messages are invalid or the request fails, it returns an API error.
func (c *Client) SendBatchPermissive(ctx context.Context, messages any, idempotencyKey string) (PermissiveBatchResult, error) {
	return c.sendBatch(ctx, messages, idempotencyKey, "permissive")
}

func (c *Client) sendBatch(ctx context.Context, messages any, key, mode string) (PermissiveBatchResult, error) {
	var result PermissiveBatchResult
	if err := c.request(ctx, http.MethodPost, "/emails/batch", messages, key, mode, &result); err != nil {
		return PermissiveBatchResult{}, err
	}
	if result.Data == nil {
		return PermissiveBatchResult{}, errors.New("invalid Sendtern response: missing batch data")
	}
	for _, email := range result.Data {
		if email.ID == "" {
			return PermissiveBatchResult{}, errors.New("invalid Sendtern response: missing batch email ID")
		}
	}
	return result, nil
}

var emailID = regexp.MustCompile(`^[A-Za-z0-9_-]+$`)

// Get retrieves an email and its delivery timeline as a JSON object.
func (c *Client) Get(ctx context.Context, id string) (map[string]any, error) {
	var result map[string]any
	if err := c.get(ctx, id, &result); err != nil {
		return nil, err
	}
	if responseID, _ := result["id"].(string); responseID == "" {
		return nil, errors.New("invalid Sendtern response: missing email ID")
	}
	return result, nil
}

// GetEmail retrieves an email and its delivery timeline as typed fields.
func (c *Client) GetEmail(ctx context.Context, id string) (Email, error) {
	var result Email
	if err := c.get(ctx, id, &result); err != nil {
		return Email{}, err
	}
	if result.ID == "" {
		return Email{}, errors.New("invalid Sendtern response: missing email ID")
	}
	return result, nil
}

func (c *Client) get(ctx context.Context, id string, result any) error {
	if !emailID.MatchString(id) {
		return errors.New("invalid email ID")
	}
	return c.request(ctx, http.MethodGet, "/emails/"+id, nil, "", "", result)
}

func (c *Client) request(ctx context.Context, method, path string, payload any, key, batchMode string, result any) error {
	var body io.Reader
	if payload != nil {
		encoded, err := json.Marshal(payload)
		if err != nil {
			return fmt.Errorf("encode Sendtern request: %w", err)
		}
		body = bytes.NewReader(encoded)
	}
	req, err := http.NewRequestWithContext(ctx, method, c.baseURL+path, body)
	if err != nil {
		return err
	}
	req.Header.Set("Authorization", "Bearer "+c.key)
	req.Header.Set("Accept", "application/json")
	if body != nil {
		req.Header.Set("Content-Type", "application/json")
	}
	if key != "" {
		if strings.TrimSpace(key) == "" {
			return errors.New("invalid Sendtern idempotency key")
		}
		req.Header.Set("Idempotency-Key", key)
	}
	if batchMode != "" {
		req.Header.Set("X-Batch-Validation", batchMode)
	}
	response, err := c.http.Do(req)
	if err != nil {
		return err
	}
	defer response.Body.Close()
	if response.StatusCode < 200 || response.StatusCode >= 300 {
		return readAPIError(response)
	}

	data, err := io.ReadAll(io.LimitReader(response.Body, responseLimit+1))
	if err != nil {
		return fmt.Errorf("read Sendtern response: %w", err)
	}
	if len(data) > responseLimit {
		return errors.New("Sendtern response exceeds 8 MiB")
	}
	if err := json.Unmarshal(data, result); err != nil {
		return fmt.Errorf("decode Sendtern response: %w", err)
	}
	return nil
}

func readAPIError(response *http.Response) *APIError {
	var failure struct {
		Name    string `json:"name"`
		Message string `json:"message"`
	}
	if data, err := io.ReadAll(io.LimitReader(response.Body, errorBodyLimit+1)); err == nil && len(data) <= errorBodyLimit {
		_ = json.Unmarshal(data, &failure)
	}
	if strings.TrimSpace(failure.Message) == "" {
		failure.Message = fmt.Sprintf("Sendtern request failed (HTTP %d)", response.StatusCode)
	}
	return &APIError{
		Status:     response.StatusCode,
		Code:       failure.Name,
		Message:    failure.Message,
		RetryAfter: response.Header.Get("Retry-After"),
	}
}
