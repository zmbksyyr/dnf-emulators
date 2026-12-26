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

func TestDirectoryPilot(t *testing.T) {
	checkDirectoryFixture(t, 10, []uint32{10}, []uint32{84}, 84, 5392)
}

func TestDirectoryFull(t *testing.T) {
	checkDirectoryFixture(t, 0, []uint32{10, 19, 23, 27, 31, 32, 35, 37, 38, 40, 42, 43, 13, 54, 18, 2, 6},
		[]uint32{84, 74, 74, 74, 74, 71, 71, 71, 71, 71, 71, 71, 74, 71, 74, 84, 84}, 1264, 81040)
}

func checkDirectoryFixture(t *testing.T, gid uint64, ids, counts []uint32, wantTotal, size int) {
	t.Helper()
	dir := filepath.FromSlash("../../../../../../../../udp-probe/evidence/old-channel-fixtures")
	raw, err := os.ReadFile(filepath.Join(dir, "directory.bin"))
	if err != nil {
		t.Fatal(err)
	}
	if got := fmt.Sprintf("%x", sha256.Sum256(raw)); got != "063d4e8773468fcc662e05f7e2eaf2dbe4d212a5d370ae8c6c16319ab6b70e3c" {
		t.Fatalf("fixture sha256=%s", got)
	}
	base := Config{ServerID: 1, ChannelID: 10, Name: "Local Test", MaxUsers: 10}
	cfg, err := base.WithDirectoryFixtures(dir, gid)
	if err != nil {
		t.Fatal(err)
	}
	const address = "127.0.0.2:39501"
	data, err := cfg.Directory(address)
	if err != nil {
		t.Fatal(err)
	}
	le := binary.LittleEndian
	if len(data) != size || le.Uint32(data) != uint32(len(ids)) {
		t.Fatalf("length=%d want=%d or wrong group count (want %d)", len(data), size, len(ids))
	}
	var host [32]byte
	copy(host[:], "127.0.0.2")
	off, total := 4, 0
	capacities := make(map[uint32]int)
	zeroCount := 0
	for i, id := range ids {
		gotID, count := le.Uint32(data[off:]), le.Uint32(data[off+4:])
		if gotID != id || count != counts[i] {
			t.Fatalf("group[%d]=%d:%d want %d:%d", i, gotID, count, id, counts[i])
		}
		off += 8
		for j := uint32(0); j < count; j++ {
			rec := data[off : off+64]
			if !bytes.Equal(rec[:28], raw[off:off+28]) {
				t.Fatalf("gid=%d record=%d name/capacity/zero changed at offset %d", id, j, off)
			}
			capacities[le.Uint32(rec[20:])]++
			if le.Uint32(rec[24:]) == 0 {
				zeroCount++
			}
			if !bytes.Equal(rec[28:60], host[:]) || le.Uint32(rec[60:]) != 39501 {
				t.Fatalf("gid=%d record=%d host=%q port=%d want %s", id, j, rec[28:60], le.Uint32(rec[60:]), address)
			}
			off += 64
			total++
		}
	}
	if total != wantTotal || !bytes.Equal(data[off:], []byte{0, 0, 0, 0}) {
		t.Fatalf("total=%d want=%d tail=%x", total, wantTotal, data[off:])
	}
	t.Logf("groups=%d gids=%v counts=%v records=%d bytes=%d stride=64 tail=%x endpoint=%s rewritten=%d preserved[0:28]=%d", le.Uint32(data), ids, counts, total, len(data), data[off:], address, total, total)
	want500, want600 := 108, 1156
	if gid == 10 {
		want500, want600 = 8, 76
	}
	if len(capacities) != 2 || capacities[500] != want500 || capacities[600] != want600 || zeroCount != wantTotal {
		t.Fatalf("capacity=%v zero=0 count=%d want 500:%d 600:%d zero=0 count=%d", capacities, zeroCount, want500, want600, wantTotal)
	}
	t.Logf("capacity=500:%d 600:%d zero=0 verified=%d/%d", capacities[500], capacities[600], zeroCount, total)
	checkDirectoryWire(t, cfg, address, base.Script(), data)
}

func checkDirectoryWire(t *testing.T, cfg Config, address string, script, directory []byte) {
	t.Helper()
	raw, err := hex.DecodeString(capturedRequests)
	if err != nil {
		t.Fatal(err)
	}
	for _, cached := range []bool{false, true} {
		server, client := net.Pipe()
		defer client.Close()
		client.SetDeadline(time.Now().Add(5 * time.Second))
		done := make(chan error, 1)
		go func() { done <- Handle(server, cfg, address, func(map[string]any) {}) }()
		var key []byte
		for i, request := range [][]byte{raw[:43], raw[43:54], raw[54:]} {
			if cached && i == 1 {
				continue
			}
			if _, err := client.Write(request); err != nil {
				t.Fatal(err)
			}
			var h [11]byte
			if _, err := io.ReadFull(client, h[:]); err != nil {
				t.Fatal(err)
			}
			n := binary.LittleEndian.Uint32(h[2:])
			if n < 11 || n > 1<<20 || h[0] != 1 || h[1] != request[1]+1 || h[10] != 1 {
				t.Fatalf("bad response header %x", h)
			}
			body := make([]byte, n-11)
			if _, err := io.ReadFull(client, body); err != nil {
				t.Fatal(err)
			}
			switch h[1] {
			case 12:
				if len(body) != 36 {
					t.Fatalf("bad greeting size %d", len(body))
				}
				key = body[4:20]
			case 10:
				if !bytes.Equal(decryptLegacyTest(t, key, body), append(bytes.Clone(script), make([]byte, (-len(script))&15)...)) {
					t.Fatal("msg10 changed")
				}
			case 18:
				if !bytes.Equal(decryptLegacyTest(t, key, body), directory) {
					t.Fatal("msg18 directory mismatch")
				}
			}
		}
		if err := <-done; err != nil {
			t.Fatal(err)
		}
		t.Logf("net.Pipe cached=%t msg18 roundtrip OK", cached)
	}
}

func TestDirectorySelection(t *testing.T) {
	le := binary.LittleEndian
	raw := le.AppendUint32(nil, 3)
	for _, id := range []uint32{1, 2, 3} {
		raw = le.AppendUint32(raw, id)
		raw = le.AppendUint32(raw, 1)
		raw = append(raw, make([]byte, 64)...)
	}
	raw = append(raw, 0, 0, 0, 0)
	selected, err := selectDirectory(raw, 2)
	if err != nil || len(selected) != 80 || le.Uint32(selected[4:]) != 2 {
		t.Fatalf("middle group selection failed: %v", err)
	}
	if _, err = selectDirectory(raw, 4); err == nil {
		t.Fatal("missing group accepted")
	}
	raw[len(raw)-1] = 1
	if _, err = selectDirectory(raw, 2); err == nil {
		t.Fatal("invalid tail accepted")
	}
	le.PutUint32(raw[8:], 0xffffffff)
	raw[len(raw)-1] = 0
	if _, err = selectDirectory(raw, 0); err == nil {
		t.Fatal("oversize count accepted")
	}
}
