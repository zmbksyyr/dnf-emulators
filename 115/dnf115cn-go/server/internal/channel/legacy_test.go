package channel

import (
	"bytes"
	"compress/zlib"
	"crypto/aes"
	"encoding/binary"
	"encoding/hex"
	"io"
	"net"
	"testing"
	"time"
)

func syntheticLegacyDirectory() []byte {
	var b []byte
	b = binary.LittleEndian.AppendUint32(b, 2)
	for gi, pair := range [][2]uint32{{10, 2}, {19, 1}} {
		b = binary.LittleEndian.AppendUint32(b, pair[0])
		b = binary.LittleEndian.AppendUint32(b, pair[1])
		for r := uint32(0); r < pair[1]; r++ {
			rec := make([]byte, 64)
			copy(rec, "#ch.1")
			binary.LittleEndian.PutUint32(rec[20:], uint32(600-gi*100))
			copy(rec[28:], "127.0.0.2")
			binary.LittleEndian.PutUint32(rec[60:], uint32(10011+gi*1000)+r)
			b = append(b, rec...)
		}
	}
	for len(b)%16 != 0 {
		b = append(b, 0)
	}
	return b
}

func decryptLegacyTest(t *testing.T, key []byte, body []byte) []byte {
	t.Helper()
	zr, err := zlib.NewReader(bytes.NewReader(body))
	if err != nil {
		t.Fatal(err)
	}
	ciphertext, err := io.ReadAll(zr)
	if err != nil {
		t.Fatal(err)
	}
	if err := zr.Close(); err != nil {
		t.Fatal(err)
	}
	if len(ciphertext)%aes.BlockSize != 0 {
		t.Fatalf("cipher length %d", len(ciphertext))
	}
	block, err := aes.NewCipher(key)
	if err != nil {
		t.Fatal(err)
	}
	plain := make([]byte, len(ciphertext))
	for off := 0; off < len(plain); off += aes.BlockSize {
		block.Decrypt(plain[off:off+aes.BlockSize], ciphertext[off:off+aes.BlockSize])
	}
	return plain
}

func TestLegacyTokenAndFrame(t *testing.T) {
	token := LegacyToken(time.Date(2026, 12, 21, 1, 17, 0, 0, time.UTC))
	if got, want := string(token), "20261221000007"; got != want || len(token) != 14 {
		t.Fatalf("token %q want %q", got, want)
	}
	frame := LegacyFrame(12, make([]byte, 36))
	if len(frame) != 47 || frame[0] != 0x7c || frame[1] != 12 || binary.LittleEndian.Uint32(frame[2:]) != 47 || frame[10] != 1 {
		t.Fatalf("bad legacy frame header %x", frame[:11])
	}
}

func TestLegacyDirectoryAtRewritesEveryRecordOnlyInCopy(t *testing.T) {
	orig := syntheticLegacyDirectory()
	f := LegacyFixture{Directory: orig}
	got, err := f.DirectoryAt("127.0.0.1:39401")
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(orig, syntheticLegacyDirectory()) {
		t.Fatal("DirectoryAt mutated the fixture")
	}
	if bytes.Equal(orig, got) {
		t.Fatal("DirectoryAt did not rewrite records")
	}
	off := 4
	groups := binary.LittleEndian.Uint32(got[:4])
	records := 0
	for g := uint32(0); g < groups; g++ {
		count := binary.LittleEndian.Uint32(got[off+4 : off+8])
		off += 8
		for r := uint32(0); r < count; r++ {
			rec := got[off : off+64]
			if host := string(bytes.TrimRight(rec[28:60], "\x00")); host != "127.0.0.1" {
				t.Fatalf("record %d host %q", records, host)
			}
			if port := binary.LittleEndian.Uint32(rec[60:]); port != 39401 {
				t.Fatalf("record %d port %d", records, port)
			}
			off += 64
			records++
		}
	}
	if records != 3 {
		t.Fatalf("rewrote %d records want 3", records)
	}
	if _, err := f.DirectoryAt("192.0.2.1:39401"); err == nil {
		t.Fatal("non-loopback game address accepted")
	}
	preserved := f
	preserved.PreservePorts = true
	p, err := preserved.DirectoryAt("127.0.0.1:39401")
	if err != nil {
		t.Fatal(err)
	}
	if port := binary.LittleEndian.Uint32(p[4+8+60:]); port != 10011 {
		t.Fatalf("preserved first port %d want 10011", port)
	}
	if host := string(bytes.TrimRight(p[4+8+28:4+8+60], "\x00")); host != "127.0.0.1" {
		t.Fatalf("preserved-port host %q", host)
	}
}

func TestHandleLegacyMatchesOldThreeFrameTranscript(t *testing.T) {
	request, err := hex.DecodeString(capturedRequests)
	if err != nil {
		t.Fatal(err)
	}
	script := syntheticLegacyDirectory()[:64]
	copy(script, "[dungeon]\n")
	script[len(script)-1] = 0
	f := LegacyFixture{Script: script, Directory: syntheticLegacyDirectory()}
	token := []byte("20261221000007")
	server, client := net.Pipe()
	defer client.Close()
	_ = client.SetDeadline(time.Now().Add(3 * time.Second))
	events := 0
	done := make(chan error, 1)
	go func() {
		done <- HandleLegacy(server, f, "127.0.0.1:39401", token, func(map[string]any) { events++ })
	}()
	go func() { _, _ = client.Write(request) }()
	response, err := io.ReadAll(client)
	if err != nil {
		t.Fatal(err)
	}
	if err := <-done; err != nil {
		t.Fatal(err)
	}
	if events != 4 {
		t.Fatalf("events %d want 4", events)
	}
	var frames []struct {
		id   byte
		body []byte
	}
	for off := 0; off < len(response); {
		if off+11 > len(response) {
			t.Fatalf("short frame at %d", off)
		}
		total := int(binary.LittleEndian.Uint32(response[off+2:]))
		if response[off] != 0x7c || total < 11 || off+total > len(response) {
			t.Fatalf("bad header at %d: %x", off, response[off:off+11])
		}
		frames = append(frames, struct {
			id   byte
			body []byte
		}{response[off+1], response[off+11 : off+total]})
		off += total
	}
	if len(frames) != 3 || frames[0].id != 12 || frames[1].id != 10 || frames[2].id != 18 {
		t.Fatalf("frames %+v", frames)
	}
	greeting := frames[0].body
	if len(greeting) != 36 || !bytes.Equal(greeting[4:18], token) || !bytes.Equal(greeting[:4], make([]byte, 4)) {
		t.Fatalf("greeting %x", greeting)
	}
	key := append(append([]byte{}, token...), 0, 0)
	if plain := decryptLegacyTest(t, key, frames[1].body); !bytes.Equal(plain, script) {
		t.Fatalf("script mismatch %x", plain[:32])
	}
	directory := decryptLegacyTest(t, key, frames[2].body)
	if !bytes.Contains(directory, append(append([]byte("127.0.0.1"), 0), 0)) {
		t.Fatal("rewritten host missing from decrypted directory")
	}
	if binary.LittleEndian.Uint32(directory[4+8+60:]) != 39401 {
		t.Fatal("rewritten port missing from decrypted directory")
	}
}

func TestHandleLegacyCachedScriptSkipsReply10(t *testing.T) {
	request, err := hex.DecodeString(capturedRequests)
	if err != nil {
		t.Fatal(err)
	}
	// A fresh connection with the script already cached carries 11 then 17,
	// with no msg 9 header or empty body between them.
	cached := append(append([]byte(nil), request[:43]...), request[54:]...)
	if len(cached) != 78 {
		t.Fatalf("cached request length %d", len(cached))
	}
	f := LegacyFixture{Script: syntheticLegacyDirectory()[:64], Directory: syntheticLegacyDirectory()}
	token := []byte("20261221000007")
	server, client := net.Pipe()
	defer client.Close()
	_ = client.SetDeadline(time.Now().Add(3 * time.Second))
	done := make(chan error, 1)
	go func() {
		done <- HandleLegacy(server, f, "127.0.0.1:39401", token, func(map[string]any) {})
	}()
	go func() { _, _ = client.Write(cached) }()
	response, err := io.ReadAll(client)
	if err != nil {
		t.Fatal(err)
	}
	if err := <-done; err != nil {
		t.Fatal(err)
	}
	var ids []byte
	for off := 0; off < len(response); {
		total := int(binary.LittleEndian.Uint32(response[off+2:]))
		if response[off] != 0x7c || total < 11 || off+total > len(response) {
			t.Fatalf("bad cached response header at %d", off)
		}
		ids = append(ids, response[off+1])
		off += total
	}
	if !bytes.Equal(ids, []byte{12, 18}) {
		t.Fatalf("cached response ids %v want [12 18]", ids)
	}
}
