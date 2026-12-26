package channel

import (
	"bytes"
	"crypto/sha256"
	"encoding/binary"
	"encoding/hex"
	"fmt"
	"io"
	"net"
	"os"
	"path/filepath"
	"testing"
	"time"
)

func TestScriptFixtureRawBytes(t *testing.T) {
	path := filepath.FromSlash("../../../../../../../../udp-probe/evidence/old-channel-fixtures/script.bin")
	original, err := os.ReadFile(path)
	if err != nil {
		t.Fatal(err)
	}
	const wantHash = "a7ab1a701d00f4f56946080c7b3ca68d3f3e1e375fdae7fb32f40eced96e8a11"
	if got := fmt.Sprintf("%x", sha256.Sum256(original)); got != wantHash {
		t.Fatalf("fixture sha256=%s", got)
	}
	cfg, err := (Config{}).WithScriptFixture(path)
	if err != nil {
		t.Fatal(err)
	}
	got := cfg.Script()
	if len(got) != 52624 || !bytes.Equal(got, original) || got[len(got)-1] != 0 {
		t.Fatalf("script bytes=%d want=52624 equal=%t trailing=%x", len(got), len(got) == len(original) && bytes.Equal(got, original), got[len(got)-1:])
	}
	if len((Config{Area: "[granfloris]", Rules: make([]int32, 11)}).Script()) == 0 {
		t.Fatal("default generated script is empty")
	}
	t.Logf("script bytes=%d sha256=%x raw_equal=true trailing_nul=%t", len(got), sha256.Sum256(got), got[len(got)-1] == 0)
}

func TestScriptFixtureHandleMsg10RoundTrip(t *testing.T) {
	path := filepath.FromSlash("../../../../../../../../udp-probe/evidence/old-channel-fixtures/script.bin")
	original, err := os.ReadFile(path)
	if err != nil {
		t.Fatal(err)
	}
	cfg, err := (Config{ServerID: 1, ChannelID: 10, Name: "Local Test", Area: "[granfloris]", Rules: make([]int32, 11), MaxUsers: 10}).WithScriptFixture(path)
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(cfg.Script(), original) {
		t.Fatal("Script did not return original fixture bytes")
	}
	raw, err := hex.DecodeString(capturedRequests)
	if err != nil {
		t.Fatal(err)
	}
	server, client := net.Pipe()
	defer client.Close()
	client.SetDeadline(time.Now().Add(5 * time.Second))
	done := make(chan error, 1)
	go func() { done <- Handle(server, cfg, "127.0.0.2:39501", func(map[string]any) {}) }()
	var key []byte
	for i, request := range [][]byte{raw[:43], raw[43:54], raw[54:]} {
		if _, err := client.Write(request); err != nil {
			t.Fatal(err)
		}
		var header [11]byte
		if _, err := io.ReadFull(client, header[:]); err != nil {
			t.Fatal(err)
		}
		n := binary.LittleEndian.Uint32(header[2:])
		if n < 11 || n > 1<<20 || header[0] != 1 || header[10] != 1 {
			t.Fatalf("bad response header %x", header)
		}
		body := make([]byte, n-11)
		if _, err := io.ReadFull(client, body); err != nil {
			t.Fatal(err)
		}
		switch header[1] {
		case 12:
			key = body[4:20]
		case 10:
			plain := decryptLegacyTest(t, key, body)
			want := append(bytes.Clone(original), make([]byte, (-len(original))&15)...)
			if !bytes.Equal(plain, want) {
				t.Fatal("msg10 decrypted bytes differ from raw script fixture")
			}
			t.Logf("msg10 frame bytes=%d decrypted bytes=%d raw script bytes=%d byte_equal=true trailing_nul=%t", n, len(plain), len(original), original[len(original)-1] == 0)
		case 18:
			if i != 2 {
				t.Fatal("msg18 arrived before msg10")
			}
		}
	}
	if err := <-done; err != nil {
		t.Fatal(err)
	}
}
