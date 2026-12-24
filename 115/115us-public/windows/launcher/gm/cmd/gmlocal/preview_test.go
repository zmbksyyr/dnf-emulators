package main

import (
	"context"
	"testing"
	"time"
)

// Isolated regression cases; execution is deferred at the user's request.
func TestPreviewCancellationDoesNotCancelReplacement(t *testing.T) {
	var p previewController
	first, finishFirst := p.begin("first")
	second, finishSecond := p.begin("second")
	defer finishSecond()
	if first.Err() != context.Canceled {
		t.Fatal("superseded read-only preview was not cancelled")
	}
	finishFirst()
	if p.stop("first") || second.Err() != nil {
		t.Fatal("stale cancellation affected the replacement")
	}
	if !p.stop("second") || second.Err() != context.Canceled {
		t.Fatal("active preview cannot be cancelled")
	}
}

func TestPreviewCancellationBypassesOperationLock(t *testing.T) {
	ctx, finish := previews.begin("cancel-while-busy")
	defer finish()
	handleMu.Lock()
	done := make(chan error, 1)
	go func() { _, err := handle("cancelPreview", map[string]any{"id": "cancel-while-busy"}); done <- err }()
	select {
	case err := <-done:
		handleMu.Unlock()
		if err != nil || ctx.Err() != context.Canceled {
			t.Fatalf("cancel err=%v context=%v", err, ctx.Err())
		}
	case <-time.After(time.Second):
		handleMu.Unlock()
		<-done
		t.Fatal("cancellation waited for the busy operation lock")
	}
}
