package channel

import (
	"bytes"
	"encoding/binary"
	"os"
	"path/filepath"
	"testing"
)

func TestWithDirectoryPortBaseAssignsPerRecordPorts(t *testing.T) {
	dir := filepath.FromSlash("../../../../../../../../udp-probe/evidence/old-channel-fixtures")
	raw, err := os.ReadFile(filepath.Join(dir, "directory.bin"))
	if err != nil {
		t.Fatal(err)
	}
	base := Config{ServerID: 1, ChannelID: 10, Name: "Local Test", MaxUsers: 10}
	cfg, err := base.WithDirectoryFixtures(dir, 0)
	if err != nil {
		t.Fatal(err)
	}
	cfg, ids, err := cfg.WithDirectoryPortBase(39501)
	if err != nil {
		t.Fatal(err)
	}
	if len(ids) != 1264 {
		t.Fatalf("identities=%d want 1264", len(ids))
	}
	if ids[0].GID != 10 || ids[0].Ordinal != 0 || ids[0].ChannelNo != 1 || ids[0].Port != 39501 || ids[0].Name != "#ch.1" {
		t.Fatalf("first identity=%+v", ids[0])
	}
	if ids[37].GID != 10 || ids[37].Ordinal != 37 || ids[37].ChannelNo != 38 || ids[37].Port != 39538 || ids[37].Name != "#ch.38" {
		t.Fatalf("38th identity=%+v", ids[37])
	}
	if last := ids[len(ids)-1]; last.Port != 39501+1263 {
		t.Fatalf("last port=%d want %d", last.Port, 39501+1263)
	}
	data, err := cfg.Directory("127.0.0.1:39401")
	if err != nil {
		t.Fatal(err)
	}
	if len(data) != len(raw) {
		t.Fatalf("directory length=%d want %d", len(data), len(raw))
	}
	if !bytes.Equal(data[len(data)-4:], []byte{0, 0, 0, 0}) {
		t.Fatalf("tail=%x", data[len(data)-4:])
	}
	le := binary.LittleEndian
	off := 4
	idx := 0
	var wantHost [32]byte
	copy(wantHost[:], "127.0.0.1")
	for g := 0; g < 17; g++ {
		gid, count := le.Uint32(data[off:]), le.Uint32(data[off+4:])
		off += 8
		for r := 0; r < int(count); r++ {
			rec := data[off : off+64]
			orig := raw[off : off+64]
			if !bytes.Equal(rec[:28], orig[:28]) {
				t.Fatalf("gid %d record %d name/capacity/zero changed", gid, r)
			}
			if !bytes.Equal(rec[28:60], wantHost[:]) {
				t.Fatalf("gid %d record %d host=%q", gid, r, rec[28:60])
			}
			wantPort := uint32(39501 + idx)
			if got := le.Uint32(rec[60:]); got != wantPort {
				t.Fatalf("gid %d record %d port=%d want %d", gid, r, got, wantPort)
			}
			off += 64
			idx++
		}
	}
	if idx != 1264 {
		t.Fatalf("records=%d want 1264", idx)
	}
	if off+4 != len(data) {
		t.Fatalf("parsed %d bytes + 4 trailing, file %d", off, len(data))
	}
	// The server default game address is unchanged by port-base rewriting.
	if cfg.ChannelID != 10 || cfg.ServerID != 1 {
		t.Fatalf("config mutated: %+v", cfg)
	}
}

func TestWithRecordIdentitySetsServerAndChannel(t *testing.T) {
	base := Config{ServerID: 1, ChannelID: 11, Name: "Local Test", MaxUsers: 10}
	id := DirectoryRecordIdentity{Port: 40629, GID: 2, Ordinal: 32, ChannelNo: 33, Name: "#ch.33"}
	got := base.WithRecordIdentity(id)
	if got.ServerID != 2 || got.ChannelID != 33 {
		t.Fatalf("identity=%d/%d want 2/33", got.ServerID, got.ChannelID)
	}
	if base.ServerID != 1 || base.ChannelID != 11 {
		t.Fatalf("original config mutated: %d/%d", base.ServerID, base.ChannelID)
	}
	// A connection outside any record port keeps the configured identity.
	got = base.WithRecordIdentity(DirectoryRecordIdentity{})
	if got.ServerID != 1 || got.ChannelID != 11 {
		t.Fatalf("zero identity changed config: %d/%d", got.ServerID, got.ChannelID)
	}
	if got.Name != "Local Test" || got.MaxUsers != 10 {
		t.Fatalf("identity copy dropped unrelated fields: %+v", got)
	}
}

func TestWithDirectoryPortBaseRejectsOverflowAndMissingFixture(t *testing.T) {
	dir := filepath.FromSlash("../../../../../../../../udp-probe/evidence/old-channel-fixtures")
	base := Config{ServerID: 1, ChannelID: 10, Name: "Local Test", MaxUsers: 10}
	if _, _, err := base.WithDirectoryPortBase(39501); err == nil {
		t.Fatal("expected error without directory fixtures")
	}
	cfg, err := base.WithDirectoryFixtures(dir, 0)
	if err != nil {
		t.Fatal(err)
	}
	if _, _, err := cfg.WithDirectoryPortBase(65535); err == nil {
		t.Fatal("expected overflow error")
	}
}
