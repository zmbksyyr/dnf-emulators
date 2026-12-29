package channel

import (
	"encoding/binary"
	"os"
	"path/filepath"
	"testing"
)

func TestScriptChannelRowTypesFromServerSections(t *testing.T) {
	// GBK bytes for the Chinese names are not needed to read row number/type.
	script := []byte("[dungeon]\n  `[ozma_raid]` `x`\n[/dungeon]\n" +
		"[server] 2\n" +
		"   1 `trade` 3 `[trade]` 0.0 0.0 ``\n" +
		"   11 `ozma` 76 `[ozma_raid]` 0.0 0.0 ``\n" +
		"   33 `sky` 22 `[sky_of_1k_seas]` 0.0 0.0 ``\n" +
		"[/server]\n" +
		"[server] 43\n" +
		"   14 `ispins` 81 `[ispins_legion]` 0.0 ``\n" +
		"   111 `inae` 111 `[inae_dusk_war_raid]` 0.0 ``\n" +
		"[/server]\n")
	got := scriptChannelRowTypes(script)
	want := map[[2]uint32]uint32{
		{2, 1}:    3,
		{2, 11}:   76,
		{2, 33}:   22,
		{43, 14}:  81,
		{43, 111}: 111,
	}
	if len(got) != len(want) {
		t.Fatalf("types=%v want %v", got, want)
	}
	for k, v := range want {
		if got[k] != v {
			t.Fatalf("type[%v]=%d want %d", k, got[k], v)
		}
	}
}

func TestWithRecordIdentityCarriesScriptType(t *testing.T) {
	base := Config{ServerID: 1, ChannelID: 11, Type: 22, Name: "Local Test", MaxUsers: 10}
	// A raid record row type 76 overrides the ordinary default.
	got := base.WithRecordIdentity(DirectoryRecordIdentity{Port: 40629, GID: 2, Ordinal: 32, ChannelNo: 33, Name: "#ch.33", Type: 76})
	if got.ServerID != 2 || got.ChannelID != 33 || got.Type != 76 {
		t.Fatalf("identity=%d/%d type=%d want 2/33/76", got.ServerID, got.ChannelID, got.Type)
	}
	if base.ServerID != 1 || base.ChannelID != 11 || base.Type != 22 {
		t.Fatalf("original config mutated: %+v", base)
	}
	// Unknown type leaves the configured default unchanged.
	got = base.WithRecordIdentity(DirectoryRecordIdentity{Port: 40629, GID: 2, Ordinal: 32, ChannelNo: 33, Name: "#ch.33"})
	if got.Type != 22 {
		t.Fatalf("unknown record type overwrote config: %d", got.Type)
	}
}

func TestWithDirectoryPortBaseReadsRowTypeFromScript(t *testing.T) {
	// One directory group (gid 2) with two records: #ch.1 and #ch.33.
	raw := binary.LittleEndian.AppendUint32(nil, 1)
	raw = binary.LittleEndian.AppendUint32(raw, 2)
	raw = binary.LittleEndian.AppendUint32(raw, 2)
	for _, name := range []string{"#ch.1", "#ch.33"} {
		rec := make([]byte, 64)
		copy(rec[:20], name)
		binary.LittleEndian.PutUint32(rec[20:24], 600)
		copy(rec[28:44], "127.0.0.1")
		binary.LittleEndian.PutUint32(rec[60:64], 39401)
		raw = append(raw, rec...)
	}
	// The native fixture ends with four zero bytes after the last group.
	raw = append(raw, 0, 0, 0, 0)
	script := []byte("[server] 2\n" +
		"   1 `trade` 3 `[trade]` 0.0 0.0 ``\n" +
		"   33 `sky` 22 `[sky_of_1k_seas]` 0.0 0.0 ``\n" +
		"[/server]\n")
	cfg := Config{ServerID: 1, ChannelID: 11, Type: 10, Name: "Local Test", MaxUsers: 10, directory: raw, script: script}
	_, ids, err := cfg.WithDirectoryPortBase(39501)
	if err != nil {
		t.Fatal(err)
	}
	if len(ids) != 2 || ids[0].Type != 3 || ids[1].Type != 22 {
		t.Fatalf("record types=%+v want 3 and 22", ids)
	}
	got := cfg.WithRecordIdentity(ids[1])
	if got.ServerID != 2 || got.ChannelID != 33 || got.Type != 22 {
		t.Fatalf("identity=%d/%d type=%d want 2/33/22", got.ServerID, got.ChannelID, got.Type)
	}

	// The live 17-section fixture must resolve the chapters the same way:
	// gid 2 row 33 is 千海天 type 22, gid 2 row 11 is 奥兹玛攻坚战 type 76.
	live, err := os.ReadFile(filepath.FromSlash("../../../../run-channels13-n108-20261224-2030/script-v5-17gid-cn.bin"))
	if err != nil {
		t.Skipf("live script fixture not present: %v", err)
	}
	liveTypes := scriptChannelRowTypes(live)
	if liveTypes[[2]uint32{2, 33}] != 22 || liveTypes[[2]uint32{2, 11}] != 76 {
		t.Fatalf("live script types 2/33=%d 2/11=%d want 22/76", liveTypes[[2]uint32{2, 33}], liveTypes[[2]uint32{2, 11}])
	}
}
