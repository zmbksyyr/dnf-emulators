package world

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/pvf"
	"encoding/binary"
	"os"
	"testing"
	"unicode/utf16"
)

func encodeChannelTableUTF16LE(text string) []byte {
	u := utf16.Encode([]rune(text))
	out := make([]byte, 2, 2+len(u)*2)
	out[0], out[1] = 0xff, 0xfe
	for _, v := range u {
		var b [2]byte
		binary.LittleEndian.PutUint16(b[:], v)
		out = append(out, b[:]...)
	}
	return out
}

func channelArea(town, area uint32, x, y int32) catalog.WorldArea {
	return catalog.WorldArea{
		Town: town, Area: area,
		Definition: []pvf.Token{
			{Type: 3, Text: "[gate]"}, {Type: 0, Value: x}, {Type: 0, Value: y},
		},
		Walkable: [][4]int32{{x - 200, y - 200, 400, 400}},
	}
}

func TestStage3ChannelTownParseRoomsAndAliases(t *testing.T) {
	wc := catalog.WorldCatalog{Areas: map[string]catalog.WorldArea{
		"83/0":  channelArea(83, 0, 565, 234),
		"152/0": channelArea(152, 0, 562, 234),
		"161/0": channelArea(161, 0, 562, 234),
	}}
	raw := encodeChannelTableUTF16LE(`
[client channel info]
[channelType] 67
[seriaRoomTown] 83
[seriaRoomArea] 0
[subChannelType] 68
[/client channel info]
[client channel info]
[channelType] 82
[seriaRoomTown] 152
[seriaRoomArea] 0
[subChannelType] 83
[/client channel info]
[client channel info]
[channelType] 83
[seriaRoomTown] 161
[seriaRoomArea] 0
[/client channel info]
[client channel info]
[channelType] 85
[seriaRoomTown] 171
[seriaRoomArea] 0
[/client channel info]
[client channel info]
[channelType] 81
[/client channel info]
`)
	rooms, err := ParseChannelRooms(raw, wc)
	if err != nil {
		t.Fatal(err)
	}
	if len(rooms) != 4 {
		t.Fatalf("rooms = %d, want 4 (67,82,83 + alias 68)", len(rooms))
	}
	if r := rooms[68]; r.ChannelType != 68 || r.Town != 83 || r.Area != 0 || r.X != 565 || r.Y != 234 {
		t.Fatalf("alias 68 = %+v", r)
	}
	if r := rooms[83]; r.Town != 161 || r.X != 562 {
		t.Fatalf("defined type 83 must not be overwritten by sub alias: %+v", r)
	}
	if _, ok := rooms[85]; ok {
		t.Fatal("missing area type 85 must be skipped")
	}
	if _, ok := rooms[81]; ok {
		t.Fatal("block without room town must be skipped")
	}
}

func TestStage3ChannelTownParseRoomErrors(t *testing.T) {
	wc := catalog.WorldCatalog{Areas: map[string]catalog.WorldArea{
		"83/0": channelArea(83, 0, 565, 234),
	}}
	invalid := map[string]string{
		"duplicate": `[client channel info][channelType] 67 [seriaRoomTown] 83 [seriaRoomArea] 0[/client channel info]
[client channel info][channelType] 67 [seriaRoomTown] 83 [seriaRoomArea] 0[/client channel info]`,
		"multiple gates": `[client channel info][channelType] 67 [seriaRoomTown] 83 [seriaRoomArea] 0[/client channel info]`,
	}
	// multiple gates is tested on a custom area below; other malformed cases use raw text.
	rawDuplicate := encodeChannelTableUTF16LE(invalid["duplicate"])
	if _, err := ParseChannelRooms(rawDuplicate, wc); err == nil {
		t.Fatal("duplicate channelType must fail")
	}
	bad := wc
	bad.Areas = map[string]catalog.WorldArea{"84/0": {
		Town: 84,
		Definition: []pvf.Token{
			{Type: 3, Text: "[gate]"}, {Type: 0, Value: 100}, {Type: 0, Value: 100},
			{Type: 3, Text: "[gate]"}, {Type: 0, Value: 120}, {Type: 0, Value: 120},
		},
		Walkable: [][4]int32{{0, 0, 200, 200}},
	}}
	if _, err := ParseChannelRooms(encodeChannelTableUTF16LE(`[client channel info][channelType] 84 [seriaRoomTown] 84 [seriaRoomArea] 0[/client channel info]`), bad); err == nil {
		t.Fatal("multiple [gate] tokens must fail")
	}
	outside := wc
	outside.Areas = map[string]catalog.WorldArea{"86/0": {
		Town: 86,
		Definition: []pvf.Token{
			{Type: 3, Text: "[gate]"}, {Type: 0, Value: 500}, {Type: 0, Value: 500},
		},
		Walkable: [][4]int32{{0, 0, 200, 200}},
	}}
	if _, err := ParseChannelRooms(encodeChannelTableUTF16LE(`[client channel info][channelType] 86 [seriaRoomTown] 86 [seriaRoomArea] 0[/client channel info]`), outside); err == nil {
		t.Fatal("gate outside walkable must fail")
	}
}

func minimalContentDetails() string {
	return `
[Channel Info][type] 103 [town index] 214 [enterable condition] [level] 115 [/enterable condition][/Channel Info]
[Channel Info][type] 111 [town index] 225 [enterable condition] [level] 115 [open event] 812 [/enterable condition][/Channel Info]
[Channel Info][type] 112 [town index] 228 [enterable condition] [level] 115 [open event] 899 [/enterable condition][/Channel Info]
[Channel Info][type] 119 [town index] 239 [enterable condition] [level] 115 [/enterable condition][/Channel Info]
[Channel Info][type] 120 [town index] 228 [enterable condition] [level] 115 [open event] 899 [/enterable condition][/Channel Info]
[Channel Info][type] 121 [town index] 244 [enterable condition] [level] 115 [open event] 689 [/enterable condition][/Channel Info]
[Channel Info][type] 126 [town index] 244 [enterable condition] [level] 115 [open event] 689 [/enterable condition][/Channel Info]
[Channel Info][type] 87 [town index] 183 [enterable condition] [level] 110 [quest index] 21268 [/enterable condition][/Channel Info]
[channel info][type] 137 [town index] 10 [/channel info]
`
}

func TestStage3ChannelTownParseAdmissionsAndOverlay(t *testing.T) {
	enterable := `
[channel][type] 45 [quest index] 8672 [limit level] 95 [open event] 2449[/channel]
[channel][type] 77 [quest index] 22474 [limit level] 110 [limit grow] 2[/channel]
[channel][type] 87 [quest index] 999 [limit level] 100[/channel]
[channel][type] 103 [limit level] 50[/channel]
[channel][type] 111 [limit level] 100 [open event] 1[/channel]
`
	entries, err := ParseChannelAdmissions(encodeChannelTableUTF16LE(enterable), encodeChannelTableUTF16LE(minimalContentDetails()), nil)
	if err != nil {
		t.Fatal(err)
	}
	if len(entries) != 10 {
		t.Fatalf("admissions = %d, want 10 (5 enterable types + 5 new overlay content types)", len(entries))
	}
	if e := entries[103]; e.MinimumLevel == nil || *e.MinimumLevel != 115 || e.OpenEvent != nil || e.UnlockQuest != nil {
		t.Fatalf("overlay 103 = %+v", e)
	}
	if e := entries[111]; e.MinimumLevel == nil || *e.MinimumLevel != 115 || e.OpenEvent == nil || *e.OpenEvent != 812 || e.UnlockQuest != nil {
		t.Fatalf("overlay 111 = %+v", e)
	}
	if e := entries[112]; e.Town != 228 || e.OpenEvent == nil || *e.OpenEvent != 899 {
		t.Fatalf("overlay 112 = %+v", e)
	}
	if e := entries[119]; e.Town != 239 || e.OpenEvent != nil || e.MinimumLevel == nil || *e.MinimumLevel != 115 {
		t.Fatalf("overlay 119 = %+v", e)
	}
	if e := entries[121]; e.Town != 244 || e.OpenEvent == nil || *e.OpenEvent != 689 {
		t.Fatalf("overlay 121 = %+v", e)
	}
	if e := entries[87]; e.UnlockQuest == nil || *e.UnlockQuest != 999 || e.MinimumLevel == nil || *e.MinimumLevel != 100 {
		t.Fatalf("non-content overlapping type 87 must keep enterable values: %+v", e)
	}
	if e := entries[77]; e.MinimumGrowth == nil || *e.MinimumGrowth != 2 || e.UnlockQuest == nil || *e.UnlockQuest != 22474 {
		t.Fatalf("enterable type 77 = %+v", e)
	}
	if _, err := ParseChannelAdmissions(encodeChannelTableUTF16LE(enterable), encodeChannelTableUTF16LE(`
[Channel Info][type] 103 [town index] 214 [enterable condition] [level] 115 [/enterable condition][/Channel Info]
`), nil); err == nil {
		t.Fatal("missing content admission overlay must fail")
	}
}

func TestStage3ChannelTownProjectEligibilitySynthetic(t *testing.T) {
	level := func(v int) *int { return &v }
	table := &ChannelTownTable{
		Rooms: map[uint32]ChannelTownRoom{
			119: {ChannelType: 119, Town: 239, Area: 0, X: 562, Y: 234},
			77:  {ChannelType: 77, Town: 183, Area: 0, X: 562, Y: 234},
			45:  {ChannelType: 45, Town: 57, Area: 0, X: 565, Y: 234},
		},
		Admissions: map[uint32]ChannelTownAdmission{
			119: {ChannelType: 119, MinimumLevel: level(115), OpenEvent: level(812)},
			77:  {ChannelType: 77, MinimumLevel: level(110), MinimumGrowth: level(2), UnlockQuest: level(22474)},
			45:  {ChannelType: 45, MinimumLevel: level(95), UnlockQuest: level(8672)},
		},
	}
	if _, ok, reason := table.Project(22, 115, 2, true, nil); ok || reason != "no_room_mapping" {
		t.Fatalf("ordinary type 22 = ok %v reason %q", ok, reason)
	}
	if _, ok, reason := table.Project(119, 114, 1, true, nil); ok || reason != "level_below_channel_requirement" {
		t.Fatalf("level 114 = ok %v reason %q", ok, reason)
	}
	if room, ok, reason := table.Project(119, 115, 1, true, nil); !ok || reason != "" || room.Town != 239 || room.X != 562 || room.Y != 234 {
		t.Fatalf("level 115 type 119 = room %+v ok %v reason %q (OpenEvent must not gate)", room, ok, reason)
	}
	if _, ok, reason := table.Project(119, 115, 1, false, nil); ok || reason != "tutorial_incomplete" {
		t.Fatalf("tutorial incomplete = ok %v reason %q", ok, reason)
	}
	if _, ok, reason := table.Project(77, 110, 1, true, map[uint32]bool{22474: true}); ok || reason != "growth_below_channel_requirement" {
		t.Fatalf("growth 1 = ok %v reason %q", ok, reason)
	}
	if _, ok, reason := table.Project(77, 110, 2, true, nil); ok || reason != "unlock_quest_incomplete" {
		t.Fatalf("missing quest = ok %v reason %q", ok, reason)
	}
	if room, ok, reason := table.Project(77, 110, 2, true, map[uint32]bool{22474: true}); !ok || reason != "" || room.Town != 183 {
		t.Fatalf("eligible 77 = room %+v ok %v reason %q", room, ok, reason)
	}
	if room, ok, reason := table.Project(45, 95, 1, true, map[uint32]bool{8672: true}); !ok || reason != "" || room.Town != 57 {
		t.Fatalf("eligible 45 = room %+v ok %v reason %q", room, ok, reason)
	}
	if q, ok := table.UnlockQuest(45); !ok || q != 8672 {
		t.Fatalf("UnlockQuest(45) = %d %v", q, ok)
	}
	if _, ok := table.UnlockQuest(119); ok {
		t.Fatal("type 119 has no unlock quest")
	}
	if !table.ContainsTown(239) || table.ContainsTown(38) {
		t.Fatal("ContainsTown must reflect mapped room towns")
	}
	start := characters.Position{Town: 38, Area: 1, X: 561, Y: 234, Return: &characters.Position{Town: 39, Area: 0, X: 596, Y: 176}}
	if got, ok, reason := table.ProjectPosition(start, 119, 115, 1, true, nil); !ok || reason != "" || got.Town != 239 || got.Area != 0 || got.X != 562 || got.Y != 234 || got.Return != nil {
		t.Fatalf("eligible projection position = %+v ok %v reason %q", got, ok, reason)
	}
	if got, ok, reason := table.ProjectPosition(start, 22, 115, 1, true, nil); ok || reason != "no_room_mapping" || got.Town != 38 || got.Area != 1 || got.X != 561 || got.Y != 234 || got.Return == nil {
		t.Fatalf("unmapped projection must keep original position: got %+v ok %v reason %q", got, ok, reason)
	}
	if got, ok, reason := table.ProjectPosition(start, 119, 114, 1, true, nil); ok || reason != "level_below_channel_requirement" || got.Town != 38 || got.Return == nil {
		t.Fatalf("ineligible projection must keep original position: got %+v ok %v reason %q", got, ok, reason)
	}
}

func loadStage3WorldAndTable(t *testing.T) (*pvf.Archive, catalog.WorldCatalog, *ChannelTownTable) {
	t.Helper()
	pvfPath := os.Getenv("DNF_AMPLIFY_PVF")
	worldPath := os.Getenv("DNF_WORLD_CATALOG")
	if pvfPath == "" || worldPath == "" {
		t.Skip("DNF_AMPLIFY_PVF / DNF_WORLD_CATALOG not set")
	}
	archive, err := pvf.LoadArchive(pvf.Options{Path: pvfPath, MaxBytes: 2 << 30})
	if err != nil {
		t.Fatalf("load PVF: %v", err)
	}
	wc, err := catalog.LoadWorld(worldPath)
	if err != nil {
		t.Fatalf("load world catalog: %v", err)
	}
	table, err := LoadChannelTownTable(archive, &wc)
	if err != nil {
		t.Fatalf("load channel town table: %v", err)
	}
	return archive, wc, table
}

func TestStage3ChannelTownRealSource(t *testing.T) {
	_, wc, table := loadStage3WorldAndTable(t)
	if len(table.Rooms) != 42 {
		t.Fatalf("rooms = %d, want 42 (40 direct + 2 sub aliases)", len(table.Rooms))
	}
	for _, typ := range []uint32{85, 86, 88, 94, 114, 123, 124, 125} {
		if _, ok := table.Rooms[typ]; ok {
			t.Fatalf("missing-area type %d must not be placed", typ)
		}
	}
	if room := table.Rooms[68]; room.Town != 83 || room.Area != 0 || room.X != 565 || room.Y != 234 {
		t.Fatalf("alias 68 -> %+v", room)
	}
	if room := table.Rooms[78]; room.Town != 98 || room.Area != 0 || room.X != 565 || room.Y != 234 {
		t.Fatalf("alias 78 -> %+v", room)
	}
	wantContent := map[uint32]ChannelTownRoom{
		103: {ChannelType: 103, Town: 214, Area: 0, X: 562, Y: 234},
		111: {ChannelType: 111, Town: 225, Area: 0, X: 562, Y: 234},
		112: {ChannelType: 112, Town: 228, Area: 0, X: 562, Y: 234},
		119: {ChannelType: 119, Town: 239, Area: 0, X: 562, Y: 234},
		120: {ChannelType: 120, Town: 228, Area: 0, X: 562, Y: 234},
		121: {ChannelType: 121, Town: 244, Area: 0, X: 562, Y: 244},
		126: {ChannelType: 126, Town: 244, Area: 0, X: 562, Y: 244},
	}
	for typ, want := range wantContent {
		got, ok := table.Rooms[typ]
		if !ok || got != want {
			t.Fatalf("content room %d = %+v (ok %v), want %+v", typ, got, ok, want)
		}
	}
	if _, ok := table.Rooms[22]; ok {
		t.Fatal("ordinary channel type 22 must not have a content room")
	}
	if len(table.Admissions) != 52 {
		t.Fatalf("admissions = %d, want 52 (46 enterable + 6 content types absent there)", len(table.Admissions))
	}
	wantEvent := map[uint32]int{103: 0, 111: 812, 112: 899, 119: 0, 120: 899, 121: 689, 126: 689}
	for typ, event := range wantEvent {
		e, ok := table.Admissions[typ]
		if !ok || e.MinimumLevel == nil || *e.MinimumLevel != 115 || e.MinimumGrowth != nil || e.UnlockQuest != nil {
			t.Fatalf("content admission %d = %+v (ok %v)", typ, e, ok)
		}
		if event == 0 && e.OpenEvent != nil || event != 0 && (e.OpenEvent == nil || *e.OpenEvent != event) {
			t.Fatalf("content admission %d open event = %v, want %d", typ, e.OpenEvent, event)
		}
	}
	if e := table.Admissions[87]; e.UnlockQuest != nil {
		t.Fatalf("non-content overlapping type 87 must keep enterable admission (no quest), got %+v", e)
	}
	if _, ok, reason := table.Project(22, 115, 2, true, nil); ok || reason != "no_room_mapping" {
		t.Fatalf("ordinary channel project = ok %v reason %q", ok, reason)
	}
	if _, ok, reason := table.Project(119, 114, 2, true, nil); ok || reason != "level_below_channel_requirement" {
		t.Fatalf("119 at level 114 = ok %v reason %q", ok, reason)
	}
	if room, ok, reason := table.Project(119, 115, 2, true, nil); !ok || reason != "" || room.Town != 239 || room.X != 562 || room.Y != 234 {
		t.Fatalf("119 at level 115 = room %+v ok %v reason %q", room, ok, reason)
	}
	if room, ok, reason := table.Project(111, 115, 2, true, nil); !ok || reason != "" || room.Town != 225 {
		t.Fatalf("111 at level 115 = room %+v ok %v reason %q", room, ok, reason)
	}
	if _, ok, reason := table.Project(45, 95, 2, true, nil); ok || reason != "unlock_quest_incomplete" {
		t.Fatalf("45 without quest = ok %v reason %q", ok, reason)
	}
	if room, ok, reason := table.Project(45, 95, 2, true, map[uint32]bool{8672: true}); !ok || reason != "" || room.Town != 57 {
		t.Fatalf("45 with quest = room %+v ok %v reason %q", room, ok, reason)
	}
	if _, ok, reason := table.Project(45, 95, 2, false, map[uint32]bool{8672: true}); ok || reason != "tutorial_incomplete" {
		t.Fatalf("45 tutorial incomplete = ok %v reason %q", ok, reason)
	}

	session := Session{Catalog: &wc, Role: characters.Role{Level: 115}}
	for typ, want := range wantContent {
		pos := characters.Position{Town: want.Town, Area: want.Area, X: want.X, Y: want.Y}
		if err := session.Validate(pos); err != nil {
			t.Fatalf("content room %d landing %v failed world.Validate: %v", typ, pos, err)
		}
	}
}
