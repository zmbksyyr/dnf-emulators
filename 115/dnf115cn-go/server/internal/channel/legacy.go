package channel

import (
	"bytes"
	"encoding/binary"
	"fmt"
	"io"
	"net"
	"os"
	"path/filepath"
	"strconv"
	"time"
)

// LegacyFixture is the plaintext recovered from the old 1.1.0 transparent
// server after reversing its wire encryption. The script keeps its trailing
// NUL; the directory keeps its four trailing zero bytes.
type LegacyFixture struct {
	Script        []byte
	Directory     []byte
	PreservePorts bool
}

// LegacyToken returns the 14 ASCII bytes the old server put in reply 12:
// local calendar date YYYYMMDD followed by its configured keySuffix 000007.
// Callers should pass a time already converted to UTC+8.
func LegacyToken(t time.Time) []byte {
	return []byte(t.Format("20060102") + "000007")
}

// LegacyFrame is the reply framing measured from the old server: first byte
// 0x7c, one-byte message id, total length including this 11-byte header.
func LegacyFrame(id byte, body []byte) []byte {
	b := make([]byte, 11, 11+len(body))
	b[0] = 0x7c
	b[1] = id
	b[10] = 1
	binary.LittleEndian.PutUint32(b[2:], uint32(11+len(body)))
	return append(b, body...)
}

// LoadLegacyFixtures reads script.bin and directory.bin from dir and validates
// their shapes before any socket is opened.
func LoadLegacyFixtures(dir string) (LegacyFixture, error) {
	var f LegacyFixture
	script, err := os.ReadFile(filepath.Join(dir, "script.bin"))
	if err != nil {
		return f, fmt.Errorf("read legacy script: %w", err)
	}
	if len(script) < 64 || len(script)%16 != 0 || !bytes.HasPrefix(script, []byte("[dungeon]")) || script[len(script)-1] != 0 {
		return f, fmt.Errorf("invalid legacy script fixture (%d bytes)", len(script))
	}
	directory, err := os.ReadFile(filepath.Join(dir, "directory.bin"))
	if err != nil {
		return f, fmt.Errorf("read legacy directory: %w", err)
	}
	if len(directory)%16 != 0 {
		return f, fmt.Errorf("legacy directory length %d is not block aligned", len(directory))
	}
	f.Script, f.Directory = script, directory
	// Validates group/record bounds and zero tail without changing f.
	if _, err := f.DirectoryAt("127.0.0.1:1"); err != nil {
		return LegacyFixture{}, fmt.Errorf("invalid legacy directory fixture: %w", err)
	}
	return f, nil
}

// DirectoryAt copies the legacy directory and rewrites the host and port in
// every 64-byte channel record to point at our own IPv4 loopback game endpoint.
// The legacy layout is: u32 groupCount; per group u32 gid, u32 count, then
// count records of name[20], u32 capacity, u32 zero, host[32], u32 port.
func (f LegacyFixture) DirectoryAt(address string) ([]byte, error) {
	host, portText, err := net.SplitHostPort(address)
	if err != nil {
		return nil, err
	}
	ip := net.ParseIP(host)
	port, portErr := strconv.Atoi(portText)
	if ip == nil || ip.To4() == nil || !ip.IsLoopback() || len(host) > 31 || portErr != nil || port < 1 || port > 65535 {
		return nil, fmt.Errorf("game address must be IPv4 loopback: %q", address)
	}
	if len(f.Directory) < 12 || len(f.Directory)%16 != 0 {
		return nil, fmt.Errorf("bad legacy directory size %d", len(f.Directory))
	}
	b := append([]byte(nil), f.Directory...)
	groups := binary.LittleEndian.Uint32(b[:4])
	if groups == 0 || groups > 1024 {
		return nil, fmt.Errorf("bad legacy group count %d", groups)
	}
	off := 4
	records := 0
	for g := uint32(0); g < groups; g++ {
		if off+8 > len(b) {
			return nil, fmt.Errorf("legacy group %d header exceeds %d bytes", g, len(b))
		}
		count := binary.LittleEndian.Uint32(b[off+4 : off+8])
		off += 8
		if count > 65535 || uint64(count)*64 > uint64(len(b)-off) {
			return nil, fmt.Errorf("legacy group %d record count %d exceeds fixture", g, count)
		}
		for r := uint32(0); r < count; r++ {
			rec := b[off : off+64]
			// The original name occupies 0..19; capacity and type are left intact.
			for i := 28; i < 60; i++ {
				rec[i] = 0
			}
			copy(rec[28:60], host)
			if !f.PreservePorts {
				binary.LittleEndian.PutUint32(rec[60:64], uint32(port))
			}
			off += 64
			records++
		}
	}
	for _, v := range b[off:] {
		if v != 0 {
			return nil, fmt.Errorf("legacy directory has non-zero trailing bytes")
		}
	}
	if records == 0 {
		return nil, fmt.Errorf("legacy directory has no channel records")
	}
	return b, nil
}

// HandleLegacy mirrors the old server transcript while keeping our bounded
// local-only behavior: read the observed 11/9/17 request triplet, derive the
// day key from token, then send replies 12/10/18 as one contiguous byte stream.
// The fixture's every game host/port is redirected to address before encryption.
func HandleLegacy(conn net.Conn, f LegacyFixture, address string, token []byte, event func(map[string]any)) error {
	defer conn.Close()
	_ = conn.SetDeadline(time.Now().Add(12 * time.Second))
	if len(token) != 14 {
		return fmt.Errorf("legacy token must be 14 bytes, got %d", len(token))
	}
	for _, c := range token {
		if c < '0' || c > '9' {
			return fmt.Errorf("legacy token must be ASCII digits")
		}
	}
	directory, err := f.DirectoryAt(address)
	if err != nil {
		return err
	}
	key := make([]byte, 16)
	copy(key, token)
	readRequest := func(step int, wantID byte, wantSize uint32) error {
		h := make([]byte, 11)
		if _, err := io.ReadFull(conn, h); err != nil {
			return err
		}
		if h[0] != 0 || h[1] != wantID || h[10] != 1 || binary.LittleEndian.Uint32(h[2:]) != wantSize {
			return fmt.Errorf("unexpected legacy channel header at step %d: %x", step, h)
		}
		if wantSize > 11 {
			if _, err := io.CopyN(io.Discard, conn, int64(wantSize-11)); err != nil {
				return err
			}
		}
		return nil
	}
	if err := readRequest(0, 11, 43); err != nil {
		return err
	}
	// First exchange is 11/9/17. Once a client has the script cached, its
	// fresh connection carries only 11/17 (observed from 56.5.15.0 after our
	// first full legacy-shaped response); no script frame is sent then.
	next := make([]byte, 11)
	if _, err := io.ReadFull(conn, next); err != nil {
		return err
	}
	cachedScript := next[1] == 17
	if cachedScript {
		if next[0] != 0 || next[10] != 1 || binary.LittleEndian.Uint32(next[2:]) != 35 {
			return fmt.Errorf("unexpected legacy cached header at step 1: %x", next)
		}
		if _, err := io.CopyN(io.Discard, conn, 24); err != nil {
			return err
		}
	} else {
		if next[0] != 0 || next[1] != 9 || next[10] != 1 || binary.LittleEndian.Uint32(next[2:]) != 11 {
			return fmt.Errorf("unexpected legacy channel header at step 1: %x", next)
		}
		if err := readRequest(2, 17, 35); err != nil {
			return err
		}
	}
	greeting := make([]byte, 36)
	copy(greeting[4:], token)
	dirCipher, err := encrypted(directory, key)
	if err != nil {
		return err
	}
	r12 := LegacyFrame(12, greeting)
	r18 := LegacyFrame(18, dirCipher)
	var response []byte
	replies := [][]byte{r12}
	if !cachedScript {
		scriptCipher, err := encrypted(f.Script, key)
		if err != nil {
			return err
		}
		r10 := LegacyFrame(10, scriptCipher)
		response = append(response, r10...)
		replies = append(replies, r10)
	}
	response = append(append([]byte(nil), r12...), response...)
	response = append(response, r18...)
	replies = append(replies, r18)
	if _, err := io.Copy(conn, bytes.NewReader(response)); err != nil {
		return err
	}
	for _, r := range replies {
		event(map[string]any{"kind": "legacy_channel_reply", "request": map[byte]byte{12: 11, 10: 9, 18: 17}[r[1]], "response": r[1], "bytes": len(r)})
	}
	event(map[string]any{"kind": "legacy_channel_transcript", "cached_script": cachedScript, "token": string(token), "script_plain_bytes": len(f.Script), "directory_plain_bytes": len(directory), "sent_bytes": len(response), "advertised_game": address, "preserve_original_ports": f.PreservePorts})
	return nil
}
