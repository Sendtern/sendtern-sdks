package main

import (
	"bytes"
	"context"
	"errors"
	"log"
	"net/http"
	"net/url"
	"os"

	"github.com/Sendtern/sendtern-sdks/go"
)

func check(ok bool, err error) {
	if !ok || err != nil {
		log.Fatalf("Sendtern smoke test failed: %v", err)
	}
}

func main() {
	ctx := context.Background()
	client, err := sendtern.New(os.Getenv("SENDTERN_API_KEY"), os.Getenv("SENDTERN_BASE_URL"))
	check(client != nil, err)
	mail := map[string]string{"from": "sandbox@sendtern.test", "to": "demo@example.test", "subject": "go", "text": "Hello, 🌍"}
	const key = "sdk-go-send"
	first, err := client.Send(ctx, mail, key)
	check(first.ID != "", err)
	retry, err := client.Send(ctx, mail, key)
	check(retry == first, err)
	got, err := client.Get(ctx, first.ID)
	check(got["subject"] == mail["subject"] && got["last_event"] == "queued", err)
	batch, err := client.SendBatch(ctx, []map[string]string{mail, mail}, "sdk-go-batch")
	check(len(batch.Data) == 2, err)
	mixed := []map[string]string{mail, {"from": mail["from"], "to": "invalid", "subject": "invalid row", "text": "test"}}
	_, err = client.SendBatch(ctx, mixed, "sdk-go-strict")
	var strictError *sendtern.APIError
	check(errors.As(err, &strictError) && strictError.Status == 422, nil)
	partial, err := client.SendBatchPermissive(ctx, mixed, "sdk-go-permissive")
	check(len(partial.Data) == 1 && len(partial.Errors) == 1 && partial.Errors[0].Index == 1, err)
	replayed, err := client.SendBatchPermissive(ctx, mixed, "sdk-go-permissive")
	check(len(replayed.Data) == 1 && replayed.Data[0] == partial.Data[0], err)
	capture, err := client.Capture(ctx, mail, "sdk-go-capture")
	check(capture.ID != "", err)
	page, err := client.List(ctx, sendtern.ListOptions{Limit: 1, Query: "go"})
	check(page.HasMore && len(page.Data) == 1 && page.Data[0].Subject == "go", err)
	if captureID := os.Getenv("SENDTERN_SDK_CAPTURE_ID"); captureID != "" {
		path := "/test/emails/" + captureID
		var captured sendtern.EmailID
		err = client.Request(ctx, http.MethodGet, path, nil, "", &captured)
		check(captured.ID == captureID, err)
		blob, err := client.Download(ctx, path+"/attachments/0")
		check(bytes.Equal(blob, []byte{0, 255, 10, 13}), err)
		email := "go+blocked@example.test"
		err = client.Request(ctx, http.MethodPost, "/suppressions", map[string]string{"email": email}, "", nil)
		check(err == nil, err)
		err = client.Request(ctx, http.MethodDelete, "/suppressions/"+url.PathEscape(email), nil, "", nil)
		check(err == nil, err)
		_, err = client.Download(ctx, "/emails/%2e%2e/internal")
		check(err != nil, nil)
	}
	mail["subject"] = "changed"
	_, err = client.Send(ctx, mail, key)
	var apiError *sendtern.APIError
	check(errors.As(err, &apiError) && apiError.Status == 409 && apiError.Code != "", nil)
}
