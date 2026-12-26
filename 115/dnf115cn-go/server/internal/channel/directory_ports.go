package channel

import (
	"bytes"
	"encoding/binary"
	"fmt"
	"strconv"
	"strings"
)

// DirectoryRecordIdentity describes one directory record once every record has
// been given its own loopback game port. ChannelNo is the numeric suffix of the
// record wire name (for example "#ch.38" -> 38) and is the experimental
// channel_id served for connections that arrive on Port.
type DirectoryRecordIdentity struct {
	Port      int
	GID       uint32
	Ordinal   uint32
	ChannelNo uint32
	Name      string
	// Type is the channel type declared on the script row this record names
	// ("#ch.33" -> row 33 of section "[server] 2"). Zero when no script is
	// loaded or the row is absent. The CN 56.5.15.0 reference edge sends it
	// as the fourth u32 of NOTI2435 and as login reply payload[3].
	Type uint32
}

// WithDirectoryPortBase is the multi-port experiment: instead of rewriting all
// records to one game address, each record of the loaded fixture points at
// 127.0.0.1:(base + global index in file order). The returned identities are in
// the same order. The fixture name/capacity/zero fields are kept byte-for-byte.
func (c Config) WithDirectoryPortBase(base int) (Config, []DirectoryRecordIdentity, error) {
	if c.directory == nil {
		return c, nil, fmt.Errorf("directory port base requires directory fixtures")
	}
	raw := c.directory
	le := binary.LittleEndian
	if len(raw) < 16 || len(raw)%16 != 0 {
		return c, nil, fmt.Errorf("bad directory size %d", len(raw))
	}
	groups := le.Uint32(raw)
	if groups == 0 || groups > 1024 {
		return c, nil, fmt.Errorf("invalid group count %d", groups)
	}
	if base < 1 {
		return c, nil, fmt.Errorf("invalid channel port base %d", base)
	}
	out := append([]byte(nil), raw...)
	// Channel types live on the script rows, keyed by (server section, row).
	// The directory record itself only carries "#ch.N"; its group header is
	// the "[server] N" section number.
	var rowTypes map[[2]uint32]uint32
	if len(c.script) > 0 {
		rowTypes = scriptChannelRowTypes(c.script)
	}
	var ids []DirectoryRecordIdentity
	off := 4
	for g := uint32(0); g < groups; g++ {
		if len(raw)-off < 8 {
			return Config{}, nil, fmt.Errorf("missing group header %d", g)
		}
		gid, count := le.Uint32(raw[off:]), le.Uint32(raw[off+4:])
		off += 8
		if count > 65535 || uint64(count)*64 > uint64(len(raw)-off) {
			return Config{}, nil, fmt.Errorf("invalid group %d count %d", gid, count)
		}
		for r := uint32(0); r < count; r++ {
			idx := len(ids)
			port := base + idx
			if port > 65535 {
				return Config{}, nil, fmt.Errorf("channel port %d for record %d exceeds 65535", port, idx)
			}
			rec := out[off : off+64]
			name := string(bytes.TrimRight(rec[:20], "\x00"))
			clean := strings.TrimSpace(name)
			if !strings.HasPrefix(clean, "#ch.") {
				return Config{}, nil, fmt.Errorf("record %d unexpected name %q", idx, clean)
			}
			no, err := strconv.Atoi(strings.TrimPrefix(clean, "#ch."))
			if err != nil || no < 1 || no > 0xffff {
				return Config{}, nil, fmt.Errorf("record %d invalid channel number in %q", idx, clean)
			}
			for i := 28; i < 60; i++ {
				rec[i] = 0
			}
			copy(rec[28:60], "127.0.0.1")
			le.PutUint32(rec[60:64], uint32(port))
			ids = append(ids, DirectoryRecordIdentity{Port: port, GID: gid, Ordinal: r, ChannelNo: uint32(no), Name: clean, Type: rowTypes[[2]uint32{gid, uint32(no)}]})
			off += 64
		}
	}
	for _, v := range raw[off:] {
		if v != 0 {
			return Config{}, nil, fmt.Errorf("directory has non-zero trailing bytes")
		}
	}
	if len(ids) == 0 {
		return Config{}, nil, fmt.Errorf("directory has no records")
	}
	c.directoryFixed = out
	return c, ids, nil
}

// WithRecordIdentity returns a copy of the config whose connection identity is
// the given directory record: ServerID is the record's directory group,
// ChannelID is its channel number ("#ch.33" -> 33) and Type is the channel
// type declared on that script row. CHANNELINFO, NOTI2435, the login reply and
// the actor namespace all read these three fields.
func (c Config) WithRecordIdentity(id DirectoryRecordIdentity) Config {
	if id.Port == 0 {
		return c
	}
	c.ServerID = id.GID
	c.ChannelID = id.ChannelNo
	if id.Type != 0 {
		c.Type = id.Type
	}
	return c
}
