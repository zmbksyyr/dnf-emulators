package main

import "testing"

func TestCapturedSelectorReturnFinalizerDoesNotBecomeFreshEntry(t *testing.T) {
	pending := true // armed only after a successful CMD132 scene response
	for _, id := range []uint16{623, 35} {
		if consumeSelectorReturnFinalizer(&pending, id, make([]byte, 8)) || !pending {
			t.Fatal("interleaved scene/position update consumed return state")
		}
	}
	if !consumeSelectorReturnFinalizer(&pending, 15, make([]byte, 8)) || pending {
		t.Fatal("captured automatic CMD15 would reopen the cancelled selector")
	}
	if consumeSelectorReturnFinalizer(&pending, 15, make([]byte, 8)) {
		t.Fatal("later intentional selector entry was swallowed")
	}
}

func TestSelectorFinalizerRequiresMatchingRequestShape(t *testing.T) {
	for _, body := range [][]byte{nil, {1, 0, 0, 0, 0, 0, 0, 0}} {
		pending := true
		if consumeSelectorReturnFinalizer(&pending, 15, body) || !pending {
			t.Fatal("unrelated request changed return ownership")
		}
	}
}
