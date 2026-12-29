package main

import (
	"bufio"
	"bytes"
	"compress/zlib"
	"crypto/aes"
	"encoding/binary"
	"encoding/hex"
	"encoding/json"
	"io"
	"net"
	"strings"
	"testing"
	"time"

	"dnflocal/internal/channel"
)

func TestValidateLoopback(t *testing.T) {
	for _, raw := range []string{"127.0.0.1:1", "127.0.0.1:39400", "127.0.0.1:65535"} {
		if _, err := validateLoopback(raw); err != nil {
			t.Fatalf("%s: %v", raw, err)
		}
	}
	for _, raw := range []string{"", "127.0.0.1", ":39400", "0.0.0.0:39400", "127.0.0.2:39400", "localhost:39400", "[::1]:39400", "127.0.0.1:0", "127.0.0.1:65536", "127.0.0.1:http"} {
		if _, err := validateLoopback(raw); err == nil {
			t.Fatalf("%q accepted", raw)
		}
	}
}

func TestParseOptions(t *testing.T) {
	var stderr bytes.Buffer
	o, err := parseOptions([]string{"-out", "E:/tmp/x", "-seconds", "5", "-max-connections", "2", "-advertise-game", "127.0.0.1:39401"}, &stderr)
	if err != nil {
		t.Fatal(err)
	}
	if o.listen != defaultListen || o.advertiseGame != "127.0.0.1:39401" || o.seconds != 5 || o.maxConn != 2 {
		t.Fatalf("unexpected options: %+v", o)
	}
	bad := [][]string{
		{}, {"-out", "E:/tmp/x", "-seconds", "0"}, {"-out", "E:/tmp/x", "-seconds", "901"},
		{"-out", "E:/tmp/x", "-max-connections", "0"}, {"-out", "E:/tmp/x", "-max-connections", "257"},
		{"-out", "E:/tmp/x", "-linger-seconds", "-1"}, {"-out", "E:/tmp/x", "-linger-seconds", "61"},
		{"-out", "E:/tmp/x", "-listen", "0.0.0.0:39400"}, {"-out", "E:/tmp/x", "-advertise-game", "192.0.2.1:39401"},
		{"-out", ""}, {"-out", "E:/tmp/x", "extra"},
	}
	for _, args := range bad {
		stderr.Reset()
		if _, err := parseOptions(args, &stderr); err == nil {
			t.Fatalf("args %q accepted", args)
		}
	}
}

func TestTapLogsExactBytesAndChannelReplies(t *testing.T) {
	// Captured from the F: 56.5.15.0 client after the GLauncher JSON stub.
	const captured = "000b2b0000000000000001f2f7f142f7dea0499f6bf6129fe6184fb76651875835f147e7940427c0d0aca300090b000000000000000100112300000000000000016368696e615f33340001010101010101010101012b000000"
	req, err := hex.DecodeString(captured)
	if err != nil {
		t.Fatal(err)
	}
	cfg := channel.Config{SourceHash: strings.Repeat("0", 64), ServerID: 1, ChannelID: 10, Name: "Local Test", Area: "[granfloris]", Rules: make([]int32, 11), MaxUsers: 10}
	var log bytes.Buffer
	rec := &recorder{out: &log}
	server, client := net.Pipe()
	defer client.Close()
	_ = client.SetDeadline(time.Now().Add(3 * time.Second))
	done := make(chan error, 1)
	go func() {
		tap := &tapConn{Conn: server, id: 7, rec: rec}
		done <- channel.Handle(tap, cfg, "127.0.0.1:39401", rec.emit)
	}()
	go func() {
		_, _ = client.Write(req)
	}()
	var replies [][]byte
	for _, want := range []byte{12, 10, 18} {
		header := make([]byte, 11)
		if _, err := io.ReadFull(client, header); err != nil {
			t.Fatal(err)
		}
		if header[1] != want {
			t.Fatalf("reply id %d, want %d", header[1], want)
		}
		size := int(binary.LittleEndian.Uint32(header[2:6]))
		if size < 11 || size > 1<<20 {
			t.Fatalf("bad reply size %d", size)
		}
		body := make([]byte, size-11)
		if _, err := io.ReadFull(client, body); err != nil {
			t.Fatal(err)
		}
		replies = append(replies, append(header, body...))
	}
	if err := <-done; err != nil {
		t.Fatal(err)
	}
	var received, sent []byte
	scanner := bufio.NewScanner(&log)
	for scanner.Scan() {
		var event map[string]any
		if err := json.Unmarshal(scanner.Bytes(), &event); err != nil {
			t.Fatal(err)
		}
		switch event["event"] {
		case "channel_recv_hex":
			b, err := hex.DecodeString(event["hex"].(string))
			if err != nil {
				t.Fatal(err)
			}
			received = append(received, b...)
		case "channel_send_hex":
			b, err := hex.DecodeString(event["hex"].(string))
			if err != nil {
				t.Fatal(err)
			}
			sent = append(sent, b...)
		}
	}
	if err := scanner.Err(); err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(received, req) {
		t.Fatalf("logged request mismatch: got %x want %x", received, req)
	}
	var expectedSent []byte
	for _, r := range replies {
		expectedSent = append(expectedSent, r...)
	}
	if !bytes.Equal(sent, expectedSent) {
		t.Fatalf("logged replies mismatch: got %d want %d bytes", len(sent), len(expectedSent))
	}
	// Reply 12 carries four zero bytes then 32 ASCII key characters. Reply 18
	// is zlib(AES-ECB(padded directory)), so decrypt it before checking the
	// advertised loopback game endpoint.
	keyASCII := replies[0][15:47]
	block, err := aes.NewCipher(keyASCII[:16])
	if err != nil {
		t.Fatal(err)
	}
	zr, err := zlib.NewReader(bytes.NewReader(replies[2][11:]))
	if err != nil {
		t.Fatal(err)
	}
	encryptedDirectory, err := io.ReadAll(zr)
	if err != nil {
		t.Fatal(err)
	}
	_ = zr.Close()
	if len(encryptedDirectory) < 76 || len(encryptedDirectory)%aes.BlockSize != 0 {
		t.Fatalf("decrypted directory length %d", len(encryptedDirectory))
	}
	directory := make([]byte, len(encryptedDirectory))
	for off := 0; off < len(directory); off += aes.BlockSize {
		block.Decrypt(directory[off:], encryptedDirectory[off:])
	}
	if port := binary.LittleEndian.Uint32(directory[72:76]); port != 39401 {
		t.Fatalf("advertised game port %d, want 39401", port)
	}
	if host := string(bytes.TrimRight(directory[40:72], "\x00")); host != "127.0.0.1" {
		t.Fatalf("advertised game host %q", host)
	}
}
