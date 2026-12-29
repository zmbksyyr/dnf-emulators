package probe

import (
	"net"
	"strconv"
	"testing"
	"time"
)

func TestProbeListeningAndClosed(t *testing.T) {
	ln, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	port := ln.Addr().(*net.TCPAddr).Port
	target := Target{Name: "test", Host: "127.0.0.1", Port: port}

	res := Probe(target, 500*time.Millisecond)
	_ = ln.Close()
	if !res.OK {
		t.Fatalf("Probe listening port failed: %+v", res)
	}
	if res.Address != net.JoinHostPort("127.0.0.1", strconv.Itoa(port)) {
		t.Fatalf("unexpected address %q", res.Address)
	}
	if res.DurationMs < 0 {
		t.Fatalf("duration negative: %d", res.DurationMs)
	}

	closed := Probe(target, 300*time.Millisecond)
	if closed.OK {
		t.Fatalf("Probe closed port unexpectedly succeeded: %+v", closed)
	}
	if closed.Error == "" {
		t.Fatalf("closed port probe should record error")
	}

	results := ProbeAll([]Target{
		{Name: "closed", Host: "127.0.0.1", Port: port},
	}, 200*time.Millisecond)
	if ok, detail := AllOK(results); ok || detail == "" {
		t.Fatalf("AllOK should fail for closed target, got ok=%v detail=%q", ok, detail)
	}
	// Re-listen to verify AllOK success path.
	ln2, err := net.Listen("tcp", "127.0.0.1:"+strconv.Itoa(port))
	if err != nil {
		t.Skipf("could not re-bind test port %d: %v", port, err)
	}
	defer ln2.Close()
	ok, detail := AllOK(ProbeAll([]Target{target}, 500*time.Millisecond))
	if !ok || detail != "" {
		t.Fatalf("AllOK success path got ok=%v detail=%q", ok, detail)
	}
}
