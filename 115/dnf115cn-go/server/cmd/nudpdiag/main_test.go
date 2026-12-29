package main

import (
	"bytes"
	"encoding/hex"
	"encoding/json"
	"errors"
	"net"
	"strings"
	"testing"
	"time"
)

func TestValidateListenAddress(t *testing.T) {
	good := []string{"127.0.0.1:39400", "127.0.0.1:1", "127.0.0.1:65535"}
	for _, raw := range good {
		addr, err := validateListenAddress(raw)
		if err != nil {
			t.Fatalf("%s: %v", raw, err)
		}
		if addr.IP.To4() == nil || !addr.IP.Equal(net.IPv4(127, 0, 0, 1)) || addr.Port < 1 {
			t.Fatalf("%s: got %+v", raw, addr)
		}
	}
	bad := []string{
		"", "127.0.0.1", ":39400", "0.0.0.0:39400", "127.0.0.2:39400",
		"localhost:39400", "[::1]:39400", "127.0.0.1:0", "127.0.0.1:65536",
		"127.0.0.1:-1", "127.0.0.1:http",
	}
	for _, raw := range bad {
		if _, err := validateListenAddress(raw); err == nil {
			t.Fatalf("%q was accepted", raw)
		}
	}
}

func TestParseOptions(t *testing.T) {
	var stderr bytes.Buffer
	o, err := parseOptions([]string{"-out", "E:/tmp/nudpdiag-test", "-seconds", "5", "-max-datagrams", "2"}, &stderr)
	if err != nil {
		t.Fatal(err)
	}
	if o.listen != defaultListen || o.seconds != 5 || o.maxDatagrams != 2 || o.out != "E:/tmp/nudpdiag-test" {
		t.Fatalf("unexpected options: %+v", o)
	}
	bad := [][]string{
		{},
		{"-out", "E:/tmp/x", "-seconds", "0"},
		{"-out", "E:/tmp/x", "-seconds", "901"},
		{"-out", "E:/tmp/x", "-max-datagrams", "0"},
		{"-out", "E:/tmp/x", "-max-datagrams", "1025"},
		{"-out", "E:/tmp/x", "-listen", "0.0.0.0:39400"},
		{"-out", "E:/tmp/x", "unexpected"},
		{"-out", ""},
	}
	for _, args := range bad {
		stderr.Reset()
		if _, err := parseOptions(args, &stderr); err == nil {
			t.Fatalf("args %q were accepted", args)
		}
	}
}

func TestCaptureOneDatagramIsReadOnlyAndExact(t *testing.T) {
	server, err := net.ListenUDP("udp4", &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1), Port: 0})
	if err != nil {
		t.Fatal(err)
	}
	defer server.Close()
	client, err := net.DialUDP("udp4", nil, server.LocalAddr().(*net.UDPAddr))
	if err != nil {
		t.Fatal(err)
	}
	defer client.Close()

	var logs bytes.Buffer
	type outcome struct {
		summary captureSummary
		err     error
	}
	done := make(chan outcome, 1)
	go func() {
		summary, err := capture(server, &logs, 2*time.Second, 1)
		done <- outcome{summary, err}
	}()

	payload := []byte{0x00, 0x01, 0x02, 0x7f, 0x80, 0xde, 0xad, 0xbe, 0xef, 0xff}
	if _, err := client.Write(payload); err != nil {
		t.Fatal(err)
	}
	result := <-done
	if result.err != nil {
		t.Fatal(result.err)
	}
	if result.summary.Reason != "max_datagrams" || result.summary.Datagrams != 1 || result.summary.Bytes != len(payload) {
		t.Fatalf("unexpected summary: %+v", result.summary)
	}

	decoder := json.NewDecoder(&logs)
	var got []eventRecord
	for decoder.More() {
		var ev eventRecord
		if err := decoder.Decode(&ev); err != nil {
			t.Fatal(err)
		}
		got = append(got, ev)
	}
	if len(got) != 2 {
		t.Fatalf("got %d log records: %+v", len(got), got)
	}
	if got[0].Event != "datagram" || got[0].Bytes != len(payload) || got[0].Hex != hex.EncodeToString(payload) {
		t.Fatalf("datagram log mismatch: %+v", got[0])
	}
	if got[0].Remote != client.LocalAddr().String() {
		t.Fatalf("remote %q, want %q", got[0].Remote, client.LocalAddr().String())
	}
	if got[0].Time == "" {
		t.Fatal("datagram event has no timestamp")
	}
	if got[1].Event != "stopped" || got[1].Reason != "max_datagrams" || got[1].Datagrams != 1 || got[1].TotalBytes != len(payload) {
		t.Fatalf("stop log mismatch: %+v", got[1])
	}

	// No WriteTo/Write call exists in capture; the sender must receive no reply.
	if err := client.SetReadDeadline(time.Now().Add(100 * time.Millisecond)); err != nil {
		t.Fatal(err)
	}
	buf := make([]byte, 32)
	if n, err := client.Read(buf); err == nil || n != 0 {
		t.Fatalf("passive capture replied: n=%d err=%v data=%x", n, err, buf[:n])
	}
}

func TestCaptureTimeoutIsBounded(t *testing.T) {
	server, err := net.ListenUDP("udp4", &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1), Port: 0})
	if err != nil {
		t.Fatal(err)
	}
	defer server.Close()
	var logs bytes.Buffer
	started := time.Now()
	summary, err := capture(server, &logs, 50*time.Millisecond, 4)
	elapsed := time.Since(started)
	if err != nil {
		t.Fatal(err)
	}
	if summary.Reason != "timeout" || summary.Datagrams != 0 || summary.Bytes != 0 {
		t.Fatalf("unexpected summary: %+v", summary)
	}
	if elapsed < 40*time.Millisecond || elapsed > time.Second {
		t.Fatalf("timeout elapsed %v", elapsed)
	}
	lines := strings.Split(strings.TrimSpace(logs.String()), "\n")
	if len(lines) != 1 {
		t.Fatalf("got %d log lines, want 1: %q", len(lines), logs.String())
	}
	var stop eventRecord
	if err := json.Unmarshal([]byte(lines[0]), &stop); err != nil {
		t.Fatal(err)
	}
	if stop.Event != "stopped" || stop.Reason != "timeout" || stop.Datagrams != 0 || stop.TotalBytes != 0 {
		t.Fatalf("stop log mismatch: %+v", stop)
	}
}

func TestCaptureLimitAndArgumentsGuarded(t *testing.T) {
	server, err := net.ListenUDP("udp4", &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1), Port: 0})
	if err != nil {
		t.Fatal(err)
	}
	defer server.Close()
	var logs bytes.Buffer
	if _, err := capture(server, &logs, 0, 1); err == nil {
		t.Fatal("zero timeout accepted")
	}
	if _, err := capture(server, &logs, time.Second, 0); err == nil {
		t.Fatal("zero datagram limit accepted")
	}
	// A write failure is surfaced rather than silently ignored.
	_, err = capture(server, failingWriter{}, 50*time.Millisecond, 1)
	if err == nil {
		t.Fatal("capture missed timeout with failing writer?")
	}
	var netErr net.Error
	if errors.As(err, &netErr) && netErr.Timeout() {
		t.Fatalf("timeout should not need a log write: %v", err)
	}
}

type failingWriter struct{}

func (failingWriter) Write([]byte) (int, error) {
	return 0, errors.New("write refused")
}
