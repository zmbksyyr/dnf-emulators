package channel

import (
	"encoding/binary"
	"encoding/hex"
	"io"
	"net"
	"strings"
	"testing"
	"time"
)

// Captured from the exact CN client: a coalesced key/script/directory request.
const capturedRequests = "000b2b0000000000000001f2f7f142f7dea0499f6bf6129fe6184fb76651875835f147e7940427c0d0aca300090b00000000000000010011230000000000000001554e4b4e4f574e5f5345525645525f47524f550000000000"

func TestObservedInitialAndCachedChannelRequests(t *testing.T) {
	raw, e := hex.DecodeString(capturedRequests)
	if e != nil {
		t.Fatal(e)
	}
	for _, cached := range []bool{false, true} {
		t.Run(map[bool]string{false: "initial", true: "cached"}[cached], func(t *testing.T) {
			server, client := net.Pipe()
			defer client.Close()
			client.SetDeadline(time.Now().Add(3 * time.Second))
			done := make(chan error, 1)
			cfg := Config{SourceHash: strings.Repeat("0", 64), ServerID: 1, ChannelID: 10, Name: "Local Test", Area: "[granfloris]", Rules: make([]int32, 11), MaxUsers: 10}
			go func() { done <- Handle(server, cfg, "127.0.0.2:7002", func(map[string]any) {}) }()
			requests := [][]byte{raw[:43], raw[43:54], raw[54:]}
			ids := []byte{12, 10, 18}
			if cached {
				requests = [][]byte{raw[:43], raw[54:]}
				ids = []byte{12, 18}
			}
			for i, r := range requests {
				// TCP is a stream: write each observed frame in tiny fragments.
				sent := make(chan error, 1)
				go func() {
					for off := 0; off < len(r); {
						n := 3
						if n > len(r)-off {
							n = len(r) - off
						}
						if _, e := client.Write(r[off : off+n]); e != nil {
							sent <- e
							return
						}
						off += n
					}
					sent <- nil
				}()
				h := make([]byte, 11)
				if _, e := io.ReadFull(client, h); e != nil {
					t.Fatal(e)
				}
				if h[1] != ids[i] {
					t.Fatalf("response id %d want %d", h[1], ids[i])
				}
				n := binary.LittleEndian.Uint32(h[2:])
				if n < 11 || n > 1<<20 {
					t.Fatal("bad response length")
				}
				if _, e := io.CopyN(io.Discard, client, int64(n-11)); e != nil {
					t.Fatal(e)
				}
				if e := <-sent; e != nil {
					t.Fatal(e)
				}
			}
			if e := <-done; e != nil {
				t.Fatal(e)
			}
		})
	}
}
func TestDirectoryUsesCurrentCNAddressWidth(t *testing.T) {
	c := Config{ServerID: 1, ChannelID: 10, MaxUsers: 10}
	b, e := c.Directory("127.0.0.2:7002")
	if e != nil {
		t.Fatal(e)
	}
	if len(b) != 12+20+4+4+32+4 {
		t.Fatalf("CN directory size %d", len(b))
	}
	if binary.LittleEndian.Uint32(b[len(b)-4:]) != 7002 {
		t.Fatal("port offset")
	}
}
