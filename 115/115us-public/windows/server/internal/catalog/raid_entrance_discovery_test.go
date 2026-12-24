package catalog

import (
	"dfolan/internal/catalog/pvf"
	"os"
	"testing"
)

func TestRaidEntryExplicitChannelsDoNotLeakThroughSharedTown(t *testing.T) {
	attr := ChannelAttributes{IsRaid: true, Town: 228}
	if raidEntryMatchesChannel(90, attr, 228, []uint32{112, 120}) {
		t.Fatal("unrelated raid channel inherited explicitly bound rules")
	}
	attr.IsRaid = false
	if !raidEntryMatchesChannel(112, attr, 228, []uint32{112, 120}) {
		t.Fatal("explicit source binding incorrectly required generic raid flag")
	}
	if raidEntryMatchesChannel(112, attr, 229, []uint32{112}) || raidEntryMatchesChannel(112, attr, 228, []uint32{113}) {
		t.Fatal("changed source town or channel ignored")
	}
	if raidEntryMatchesChannel(112, attr, 228, nil) {
		t.Fatal("ordinary channel became a raid without source binding")
	}
	attr.IsRaid = true
	if !raidEntryMatchesChannel(112, attr, 228, nil) {
		t.Fatal("legacy ETC raid binding lost")
	}
}

func TestRaidEntryDiscoveryRequiresHeaderTags(t *testing.T) {
	var tokens []pvf.Token
	for _, tag := range []string{"[RAID MEMBER MAX]", "[RAID START MINIMUM MEMBER]", "[RAID PARTY MAX]", "[WAITING ROOM]"} {
		tokens = append(tokens, pvf.Token{Type: 3, Text: tag})
	}
	if !raidETCEntryHeaderPresent(tokens) || raidETCEntryHeaderPresent(tokens[:3]) {
		t.Fatal("incomplete content mistaken for a raid entry")
	}
	tokens[0].Type = 6
	if raidETCEntryHeaderPresent(tokens) {
		t.Fatal("a quoted tag name is not a source declaration")
	}
}

func TestFourRaidEntrancesNativePVF(t *testing.T) {
	path := os.Getenv("DFO_PVF_CORE_TEST_ARCHIVE")
	if path == "" {
		t.Skip("current PVF required")
	}
	a, err := OpenTestArchiveCached(path, os.Getenv("DFO_PVF_CORE_TEST_SHA256"))
	if err != nil {
		t.Fatal(err)
	}
	directory, err := ImportChannelDirectory(a)
	if err != nil {
		t.Fatal(err)
	}
	entries, err := ImportRaidEntrances(a, &directory)
	if err != nil {
		t.Fatal(err)
	}
	for _, channel := range []uint32{93, 98, 107, 111, 112, 120} {
		entry, ok := entries[channel]
		if !ok || entry.MemberMax == 0 || len(entry.Waiting.Walkable) == 0 || entry.Bakal != nil {
			t.Fatalf("missing or foreign entry for %d: %+v", channel, entry)
		}
		t.Logf("channel=%d source=%s member=%d minimum=%d parties=%d waiting=%d/%d", channel, entry.Path, entry.MemberMax, entry.StartMinimum, entry.PartyMax, entry.Waiting.TownID, entry.Waiting.AreaID)
	}
	inae := entries[111]
	if inae.Path != "contents/2025/inaeduskwar/etc/inaeduskwar.etc" || inae.MemberMax != 8 || inae.StartMinimum != 1 || inae.PartyMax != 1 || inae.Waiting.TownID != 225 || inae.Waiting.AreaID != 2 {
		t.Fatalf("native Inae header mismatch: %+v", inae)
	}
	if entries[93].Asrahan == nil || entries[112].Delezie == nil || entries[120].Delezie != entries[112].Delezie || entries[82].Bakal == nil {
		t.Fatal("existing native deep rules lost")
	}
	if _, ok := entries[92]; ok {
		t.Fatal("prelude silently became the main raid")
	}
}
