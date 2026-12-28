package main

import (
	"context"
	"testing"
	"time"
)

func TestCatalogCancellationIsIndependentOfPreview(t *testing.T) {
	preview, finishPreview := previews.begin("same-id")
	defer finishPreview()
	catalog, finishCatalog := catalogReads.beginWithTimeout("same-id", 30*time.Second)
	defer finishCatalog()
	handleMu.Lock()
	done := make(chan error, 1)
	go func() { _, err := handle("cancelCatalog", map[string]any{"id": "same-id"}); done <- err }()
	select {
	case err := <-done:
		handleMu.Unlock()
		if err != nil || catalog.Err() != context.Canceled || preview.Err() != nil {
			t.Fatalf("cancel err=%v catalog=%v preview=%v", err, catalog.Err(), preview.Err())
		}
	case <-time.After(time.Second):
		handleMu.Unlock()
		<-done
		t.Fatal("catalog cancel waited for the operation lock")
	}
}
