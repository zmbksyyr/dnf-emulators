// Package channel implements the CN client's observed 11-byte directory protocol.
// Native evidence: recvCryptKey 145644040, recvChannelScript 145643580,
// recvChannelInfo 145643100, directory consumer 145640390. The 89-byte local
// capture contains messages 11/9/17 with body sizes 32/0/24 respectively.
package channel

import (
	"bytes"
	"compress/zlib"
	"crypto/aes"
	"crypto/rand"
	"encoding/binary"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"io"
	"net"
	"os"
	"strconv"
	"strings"
	"time"
)

type Config struct {
	SourceHash string   `json:"source_pvf_sha256"`
	ServerID   uint32   `json:"server_id"`
	ChannelID  uint32   `json:"channel_id"`
	Name       string   `json:"channel_name"`
	Type       uint32   `json:"online_type"`
	SourceType uint32   `json:"source_type"`
	Area       string   `json:"area"`
	Rules      []int32  `json:"rules"`
	Dungeons   []uint32 `json:"dungeon_ids"`
	MaxUsers   uint32   `json:"max_users"`
	directory  []byte
	script     []byte
	// directoryFixed is a fully rewritten directory (per-record endpoints) served
	// as-is by Directory; nil keeps the historical single-address behavior.
	directoryFixed []byte
}

func Load(path string) (Config, error) {
	var c Config
	b, e := os.ReadFile(path)
	if e != nil {
		return c, e
	}
	e = json.Unmarshal(b, &c)
	if e != nil {
		return c, e
	}
	if len(c.SourceHash) != 64 || c.ServerID == 0 || c.ChannelID == 0 || c.SourceType > 3 || len(c.Rules) != 11 || strings.ContainsAny(c.Name+c.Area, "`\r\n\x00") || c.MaxUsers == 0 {
		return c, fmt.Errorf("invalid channel source/configuration")
	}
	return c, nil
}
func (c Config) Script() []byte {
	if c.script != nil {
		return bytes.Clone(c.script)
	}
	var b strings.Builder
	fmt.Fprintf(&b, "[dungeon]\n`%s` `%s`", c.Area, strings.Trim(c.Area, "[]"))
	for _, id := range c.Dungeons {
		fmt.Fprintf(&b, " %d", id)
	}
	b.WriteString("\n[/dungeon]\n")
	fmt.Fprintf(&b, "[server]\n%d\n%d `%s` %d `%s`", c.ServerID, c.ChannelID, c.Name, c.Type, c.Area)
	for _, v := range c.Rules {
		fmt.Fprintf(&b, " %d", v)
	}
	b.WriteString(" ``\n[/server]\n")
	return []byte(b.String())
}
func (c Config) Directory(address string) ([]byte, error) {
	if c.directoryFixed != nil {
		return bytes.Clone(c.directoryFixed), nil
	}
	if c.directory != nil {
		return (LegacyFixture{Directory: c.directory}).DirectoryAt(address)
	}
	h, p, e := net.SplitHostPort(address)
	if e != nil {
		return nil, e
	}
	port, e := strconv.Atoi(p)
	if e != nil || port < 1 || port > 65535 || net.ParseIP(h) == nil || !net.ParseIP(h).IsLoopback() || len(h) > 15 {
		return nil, fmt.Errorf("game address must be IPv4 loopback")
	}
	fixed := func(s string, n int) []byte { b := make([]byte, n); copy(b, s); return b }
	b := binary.LittleEndian.AppendUint32(nil, 1)
	b = binary.LittleEndian.AppendUint32(b, c.ServerID)
	b = binary.LittleEndian.AppendUint32(b, 1)
	b = append(b, fixed(fmt.Sprintf("#%d", c.ChannelID), 20)...)
	b = binary.LittleEndian.AppendUint32(b, c.MaxUsers)
	b = binary.LittleEndian.AppendUint32(b, 0)
	// Current CN consumer at 1456408fe reads a 32-byte address field.
	b = append(b, fixed(h, 32)...)
	b = binary.LittleEndian.AppendUint32(b, uint32(port))
	return b, nil
}
func Frame(id byte, body []byte) []byte {
	b := make([]byte, 11)
	b[0] = 1
	b[1] = id
	b[10] = 1
	binary.LittleEndian.PutUint32(b[2:], uint32(11+len(body)))
	return append(b, body...)
}
func encrypted(data, key []byte) ([]byte, error) {
	if len(key) < 16 {
		return nil, fmt.Errorf("short AES key")
	}
	block, e := aes.NewCipher(key[:16])
	if e != nil {
		return nil, e
	}
	p := make([]byte, (len(data)+15)/16*16)
	copy(p, data)
	for i := 0; i < len(p); i += 16 {
		block.Encrypt(p[i:i+16], p[i:i+16])
	}
	var b bytes.Buffer
	w := zlib.NewWriter(&b)
	if _, e = w.Write(p); e != nil {
		return nil, e
	}
	if e = w.Close(); e != nil {
		return nil, e
	}
	return b.Bytes(), nil
}

// Handle rejects unexpected ordering/lengths and replies only to the three
// directory requests observed from the supplied build. It does not create roles.
func Handle(conn net.Conn, c Config, game string, event func(map[string]any)) error {
	defer conn.Close()
	conn.SetDeadline(time.Now().Add(12 * time.Second))
	directory, e := c.Directory(game)
	if e != nil {
		return e
	}
	var seed [16]byte
	if _, e = rand.Read(seed[:]); e != nil {
		return e
	}
	key := []byte(hex.EncodeToString(seed[:]))
	authenticated, scriptSent := false, false
	for step := 0; step < 4; step++ {
		h := make([]byte, 11)
		if _, e = io.ReadFull(conn, h); e != nil {
			return e
		}
		size := binary.LittleEndian.Uint32(h[2:])
		id := h[1]
		expected := map[byte]uint32{11: 43, 9: 11, 17: 35}[id]
		if h[0] != 0 || h[10] != 1 || expected == 0 || size != expected {
			return fmt.Errorf("unexpected channel header at step %d: %x", step, h)
		}
		body := make([]byte, size-11)
		if _, e = io.ReadFull(conn, body); e != nil {
			return e
		}
		var response []byte
		switch id {
		case 11:
			if authenticated || step != 0 {
				return fmt.Errorf("duplicate/out-of-order key request")
			}
			authenticated = true
			response = Frame(12, append(make([]byte, 4), key...))
		case 9:
			if !authenticated || scriptSent {
				return fmt.Errorf("out-of-order script request")
			}
			scriptSent = true
			p, e := encrypted(c.Script(), key)
			if e != nil {
				return e
			}
			response = Frame(10, p)
		case 17:
			if !authenticated {
				return fmt.Errorf("directory request before key")
			}
			p, e := encrypted(directory, key)
			if e != nil {
				return e
			}
			response = Frame(18, p)
		}
		if _, e = io.Copy(conn, bytes.NewReader(response)); e != nil {
			return e
		}
		event(map[string]any{"kind": "channel_reply", "request": id, "response": response[1], "bytes": len(response)})
		if id == 17 {
			return nil
		}
	}
	return fmt.Errorf("channel exchange exceeded bound")
}
