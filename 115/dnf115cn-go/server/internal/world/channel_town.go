package world

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/pvf"
	"encoding/binary"
	"fmt"
	"regexp"
	"strconv"
	"strings"
	"unicode/utf16"
)

const (
	ChannelInfoTablePath      = "etc/clientchannelinfo.etc"
	ChannelDetailsTablePath   = "etc/cs_channeldetails.cos"
	ChannelEnterableTablePath = "etc/enterablespecialchannel.cos"
)

// ChannelTownRoom is the source-authored landing for a content channel type.
type ChannelTownRoom struct {
	ChannelType uint32
	Town        uint32
	Area        uint32
	X, Y        uint16
}

// ChannelTownAdmission keeps the source admission fields. Nil pointers mean the
// field is absent from the source table. OpenEvent is parsed for diagnostics and
// tests only: the reference Eligible() does not evaluate it (it is the N108
// channel-tab visibility event handled elsewhere).
type ChannelTownAdmission struct {
	ChannelType   uint32
	Town          uint32
	MinimumLevel  *int
	MinimumGrowth *int
	UnlockQuest   *int
	OpenEvent     *int
}

// ChannelTownTable is the loaded channel-type -> content-town landing table.
type ChannelTownTable struct {
	Rooms      map[uint32]ChannelTownRoom
	Admissions map[uint32]ChannelTownAdmission
}

// contentAdmissionOverlayTypes are the five content families / seven channel
// types whose admission lives in etc/cs_channeldetails.cos instead of (or in
// addition to) etc/enterablespecialchannel.cos. Other overlapping types keep
// the enterable-special-channel values, matching the reference bindings.
var contentAdmissionOverlayTypes = []uint32{103, 111, 112, 119, 120, 121, 126}

var channelTableTokenPattern = regexp.MustCompile(`\[[^\[\]\r\n]+\]|[^\s\[\]]+`)

func decodeChannelTableText(raw []byte) string {
	if len(raw) >= 2 && raw[0] == 0xff && raw[1] == 0xfe {
		raw = raw[2:]
	} else if !looksUTF16LE(raw) {
		return string(raw)
	}
	u := make([]uint16, 0, len(raw)/2)
	for i := 0; i+1 < len(raw); i += 2 {
		u = append(u, binary.LittleEndian.Uint16(raw[i:i+2]))
	}
	return string(utf16.Decode(u))
}

func looksUTF16LE(raw []byte) bool {
	n := len(raw)
	if n < 8 {
		return false
	}
	if n > 400 {
		n = 400
	}
	n &^= 1
	zeroOdd, printableEven := 0, 0
	for i := 0; i+1 < n; i += 2 {
		if raw[i+1] == 0 {
			zeroOdd++
		}
		if raw[i] == '\n' || raw[i] == '\r' || (raw[i] >= 0x20 && raw[i] < 0x7f) {
			printableEven++
		}
	}
	pairs := n / 2
	return zeroOdd*10 >= pairs*9 && printableEven*10 >= pairs*8
}

func channelTableTokens(text string) []string {
	return channelTableTokenPattern.FindAllString(text, -1)
}

func channelBlocks(tokens []string, openTag, closeTag string) [][]string {
	var blocks [][]string
	for i := 0; i < len(tokens); i++ {
		if tokens[i] != openTag {
			continue
		}
		start := i + 1
		for j := start; j < len(tokens); j++ {
			if tokens[j] == closeTag {
				blocks = append(blocks, tokens[start:j])
				i = j
				break
			}
		}
	}
	return blocks
}

func channelFieldValue(block []string, tag string) (string, bool, error) {
	found := false
	var value string
	for i := 0; i+1 < len(block); i++ {
		if !strings.EqualFold(block[i], tag) {
			continue
		}
		if strings.HasPrefix(block[i+1], "[") {
			return "", false, fmt.Errorf("%s has no value", tag)
		}
		if found {
			return "", false, fmt.Errorf("duplicate %s", tag)
		}
		value, found = block[i+1], true
	}
	return value, found, nil
}

func channelFieldInt(block []string, tag string) (int, bool, error) {
	raw, found, err := channelFieldValue(block, tag)
	if err != nil || !found {
		return 0, found, err
	}
	value, err := strconv.Atoi(raw)
	if err != nil {
		return 0, true, fmt.Errorf("%s: invalid integer %q", tag, raw)
	}
	return value, true, nil
}

// ParseChannelRooms parses UTF-16LE text (used by synthetic tests). The real
// etc/clientchannelinfo.etc is a binary PVF script cell stream, loaded through
// ParseChannelRoomTokens in LoadChannelTownTable.
func ParseChannelRooms(raw []byte, wc catalog.WorldCatalog) (map[uint32]ChannelTownRoom, error) {
	return ParseChannelRoomTokens(channelTableTokens(decodeChannelTableText(raw)), wc)
}

func pvfTokenStrings(tokens []pvf.Token) []string {
	out := make([]string, 0, len(tokens))
	for _, token := range tokens {
		switch token.Type {
		case 0:
			out = append(out, strconv.Itoa(int(token.Value)))
		case 2:
			out = append(out, strconv.FormatFloat(float64(token.Number), 'f', -1, 32))
		case 3, 6:
			if strings.HasPrefix(token.Text, "[") {
				out = append(out, token.Text)
			}
		}
	}
	return out
}

// ParseChannelRoomTokens resolves [client channel info] blocks from the PVF
// script token stream (etc/clientchannelinfo.etc).
func ParseChannelRoomTokens(tokens []string, wc catalog.WorldCatalog) (map[uint32]ChannelTownRoom, error) {
	blocks := channelBlocks(tokens, "[client channel info]", "[/client channel info]")
	if len(blocks) == 0 {
		return nil, fmt.Errorf("client channel info table has no blocks")
	}
	defined := map[uint32]bool{}
	aliases := map[uint32]uint32{}
	rooms := map[uint32]ChannelTownRoom{}
	for _, block := range blocks {
		channelType, found, err := channelFieldInt(block, "[channelType]")
		if err != nil || !found || channelType <= 0 || channelType > 255 {
			return nil, fmt.Errorf("invalid client channel type")
		}
		typ := uint32(channelType)
		if defined[typ] {
			return nil, fmt.Errorf("duplicate client channel type %d", typ)
		}
		defined[typ] = true
		townRaw, hasTown, err := channelFieldInt(block, "[seriaRoomTown]")
		if err != nil {
			return nil, err
		}
		if !hasTown {
			continue
		}
		areaRaw, hasArea, err := channelFieldInt(block, "[seriaRoomArea]")
		if err != nil {
			return nil, err
		}
		if !hasArea {
			areaRaw = 0
		}
		if townRaw <= 0 || areaRaw < 0 {
			return nil, fmt.Errorf("invalid channel %d room identity", typ)
		}
		row, ok := wc.Areas[catalog.AreaKey(uint32(townRaw), uint32(areaRaw))]
		if !ok {
			continue
		}
		x, y, placed, err := channelGatePosition(row)
		if err != nil {
			return nil, fmt.Errorf("channel %d source gate: %w", typ, err)
		}
		if !placed || !worldAreaWalkable(row, x, y) {
			return nil, fmt.Errorf("channel %d source room is not placed on a walkable gate", typ)
		}
		room := ChannelTownRoom{ChannelType: typ, Town: uint32(townRaw), Area: uint32(areaRaw), X: x, Y: y}
		rooms[typ] = room

		subRaw, hasSub, err := channelFieldInt(block, "[subChannelType]")
		if err != nil {
			return nil, err
		}
		if hasSub && uint32(subRaw) != typ {
			if subRaw <= 0 || subRaw > 255 {
				return nil, fmt.Errorf("invalid subchannel %d", subRaw)
			}
			if _, exists := aliases[uint32(subRaw)]; exists {
				return nil, fmt.Errorf("duplicate subchannel %d", subRaw)
			}
			aliases[uint32(subRaw)] = typ
		}
	}
	for sub, parent := range aliases {
		if defined[sub] {
			continue
		}
		room, ok := rooms[parent]
		if !ok {
			continue
		}
		room.ChannelType = sub
		rooms[sub] = room
	}
	return rooms, nil
}

func channelGatePosition(row catalog.WorldArea) (uint16, uint16, bool, error) {
	var x, y int
	found := false
	for i, token := range row.Definition {
		if !strings.EqualFold(token.Text, "[gate]") {
			continue
		}
		if i+2 >= len(row.Definition) {
			return 0, 0, false, fmt.Errorf("truncated gate")
		}
		if found {
			return 0, 0, false, fmt.Errorf("multiple gate tokens")
		}
		xt, yt := row.Definition[i+1], row.Definition[i+2]
		if xt.Type != 0 || yt.Type != 0 || xt.Value < 0 || xt.Value > 65535 || yt.Value < 0 || yt.Value > 65535 {
			return 0, 0, false, fmt.Errorf("invalid gate coordinates")
		}
		x, y, found = int(xt.Value), int(yt.Value), true
	}
	if !found {
		return 0, 0, false, nil
	}
	return uint16(x), uint16(y), true, nil
}

func worldAreaWalkable(row catalog.WorldArea, x, y uint16) bool {
	for _, rect := range row.Walkable {
		if Contains(rect, x, y) {
			return true
		}
	}
	return false
}

func parseChannelAdmissionFields(block []string, levelTag, growTag string) (level, quest, event, growth *int, err error) {
	if level != nil {
		return
	}
	v, has, e := channelFieldInt(block, levelTag)
	if e != nil {
		err = e
		return
	}
	if has {
		if v < 1 {
			err = fmt.Errorf("invalid %s %d", levelTag, v)
			return
		}
		vv := v
		level = &vv
	}
	v, has, e = channelFieldInt(block, growTag)
	if e != nil {
		err = e
		return
	}
	if has {
		if v < 0 {
			err = fmt.Errorf("invalid %s %d", growTag, v)
			return
		}
		vv := v
		growth = &vv
	}
	v, has, e = channelFieldInt(block, "[quest index]")
	if e != nil {
		err = e
		return
	}
	if has {
		if v < -1 {
			err = fmt.Errorf("invalid quest index %d", v)
			return
		}
		if v > 0 {
			vv := v
			quest = &vv
		}
	}
	v, has, e = channelFieldInt(block, "[open event]")
	if e != nil {
		err = e
		return
	}
	if has {
		if v < 0 {
			err = fmt.Errorf("invalid open event %d", v)
			return
		}
		vv := v
		event = &vv
	}
	return
}

func parseIntegerChannelBlocks(raw []byte, openTag, closeTag, typeTag, levelTag, growTag string) (map[uint32]ChannelTownAdmission, error) {
	tokens := channelTableTokens(decodeChannelTableText(raw))
	blocks := channelBlocks(tokens, openTag, closeTag)
	out := map[uint32]ChannelTownAdmission{}
	for _, block := range blocks {
		typRaw, found, err := channelFieldInt(block, typeTag)
		if err != nil || (openTag == "[channel]" && (!found || typRaw < 0)) {
			return nil, fmt.Errorf("invalid %s channel type", openTag)
		}
		if !found {
			continue
		}
		typ := uint32(typRaw)
		if typ == 0 || typ > 255 {
			return nil, fmt.Errorf("invalid channel type %d", typRaw)
		}
		if _, exists := out[typ]; exists {
			return nil, fmt.Errorf("duplicate channel admission %d", typ)
		}
		entry := ChannelTownAdmission{ChannelType: typ}
		if townRaw, hasTown, e := channelFieldInt(block, "[town index]"); e != nil {
			return nil, e
		} else if hasTown {
			if townRaw <= 0 {
				return nil, fmt.Errorf("invalid channel %d town index", typ)
			}
			entry.Town = uint32(townRaw)
		}
		searchBlock := block
		if openTag == "[Channel Info]" {
			conditions := channelBlocks(block, "[enterable condition]", "[/enterable condition]")
			if len(conditions) > 1 {
				return nil, fmt.Errorf("channel %d has multiple enterable conditions", typ)
			}
			if len(conditions) == 1 {
				searchBlock = conditions[0]
			} else {
				searchBlock = nil
			}
		}
		entry.MinimumLevel, entry.UnlockQuest, entry.OpenEvent, entry.MinimumGrowth, err = parseChannelAdmissionFields(searchBlock, levelTag, growTag)
		if err != nil {
			return nil, fmt.Errorf("channel %d admission: %w", typ, err)
		}
		out[typ] = entry
	}
	return out, nil
}

// ParseChannelAdmissions combines the 46-entry enterable table with the seven
// content-type admissions from cs_channeldetails.cos.
func ParseChannelAdmissions(enterableRaw, detailsRaw []byte, rooms map[uint32]ChannelTownRoom) (map[uint32]ChannelTownAdmission, error) {
	entries, err := parseIntegerChannelBlocks(enterableRaw, "[channel]", "[/channel]", "[type]", "[limit level]", "[limit grow]")
	if err != nil {
		return nil, fmt.Errorf("enterable special channels: %w", err)
	}
	details, err := parseIntegerChannelBlocks(detailsRaw, "[Channel Info]", "[/Channel Info]", "[type]", "[level]", "[grow]")
	if err != nil {
		return nil, fmt.Errorf("cs channel details: %w", err)
	}
	for _, typ := range contentAdmissionOverlayTypes {
		entry, ok := details[typ]
		if !ok {
			return nil, fmt.Errorf("content channel %d missing from cs_channeldetails", typ)
		}
		if rooms != nil {
			room, ok := rooms[typ]
			if !ok {
				return nil, fmt.Errorf("content channel %d has no room mapping", typ)
			}
			if entry.Town != 0 && entry.Town != room.Town {
				return nil, fmt.Errorf("content channel %d town %d disagrees with room town %d", typ, entry.Town, room.Town)
			}
		}
		entries[typ] = entry
	}
	for typ, room := range rooms {
		if entry, ok := entries[typ]; ok && entry.Town != 0 && entry.Town != room.Town {
			return nil, fmt.Errorf("channel %d town %d disagrees with room town %d", typ, entry.Town, room.Town)
		}
	}
	return entries, nil
}

// LoadChannelTownTable reads the three source tables from the PVF and joins
// them with the already-loaded world catalog.
func LoadChannelTownTable(archive *pvf.Archive, wc *catalog.WorldCatalog) (*ChannelTownTable, error) {
	if archive == nil || wc == nil {
		return nil, fmt.Errorf("channel town table: archive and world catalog are required")
	}
	read := func(path string) ([]byte, error) {
		raw, err := archive.ReadRaw(path)
		if err != nil {
			return nil, fmt.Errorf("read %s: %w", path, err)
		}
		return raw, nil
	}
	details, err := read(ChannelDetailsTablePath)
	if err != nil {
		return nil, err
	}
	enterable, err := read(ChannelEnterableTablePath)
	if err != nil {
		return nil, err
	}
	roomTokens, err := archive.Tokens(ChannelInfoTablePath)
	if err != nil {
		return nil, fmt.Errorf("read %s tokens: %w", ChannelInfoTablePath, err)
	}
	rooms, err := ParseChannelRoomTokens(pvfTokenStrings(roomTokens), *wc)
	if err != nil {
		return nil, err
	}
	entries, err := ParseChannelAdmissions(enterable, details, rooms)
	if err != nil {
		return nil, err
	}
	return &ChannelTownTable{Rooms: rooms, Admissions: entries}, nil
}

func (t *ChannelTownTable) ContainsTown(town uint32) bool {
	if t == nil {
		return false
	}
	for _, room := range t.Rooms {
		if room.Town == town {
			return true
		}
	}
	return false
}

// UnlockQuest reports the unlock quest required by a mapped channel type, if
// any. A mapped type with no admission entry has no prerequisite.
func (t *ChannelTownTable) UnlockQuest(channelType uint32) (uint32, bool) {
	if t == nil {
		return 0, false
	}
	if _, ok := t.Rooms[channelType]; !ok {
		return 0, false
	}
	entry, ok := t.Admissions[channelType]
	if !ok || entry.UnlockQuest == nil || *entry.UnlockQuest <= 0 {
		return 0, false
	}
	return uint32(*entry.UnlockQuest), true
}

// Project implements the reference Eligible + room landing lookup. OpenEvent is
// intentionally not evaluated; see ChannelTownAdmission.
func (t *ChannelTownTable) Project(channelType uint32, level, growth byte, tutorialComplete bool, completedQuests map[uint32]bool) (ChannelTownRoom, bool, string) {
	if t == nil {
		return ChannelTownRoom{}, false, "no_room_mapping"
	}
	room, ok := t.Rooms[channelType]
	if !ok {
		return ChannelTownRoom{}, false, "no_room_mapping"
	}
	if !tutorialComplete {
		return room, false, "tutorial_incomplete"
	}
	if entry, ok := t.Admissions[channelType]; ok {
		if entry.MinimumLevel != nil && int(level) < *entry.MinimumLevel {
			return room, false, "level_below_channel_requirement"
		}
		if entry.MinimumGrowth != nil && int(growth) < *entry.MinimumGrowth {
			return room, false, "growth_below_channel_requirement"
		}
		if entry.UnlockQuest != nil {
			if completedQuests == nil || !completedQuests[uint32(*entry.UnlockQuest)] {
				return room, false, "unlock_quest_incomplete"
			}
		}
	}
	return room, true, ""
}

// ProjectPosition applies a successful projection as a full landing override
// without a Return anchor. On a miss or ineligible channel it returns current
// unchanged together with the skip reason.
func (t *ChannelTownTable) ProjectPosition(current characters.Position, channelType uint32, level, growth byte, tutorialComplete bool, completedQuests map[uint32]bool) (characters.Position, bool, string) {
	room, ok, reason := t.Project(channelType, level, growth, tutorialComplete, completedQuests)
	if !ok {
		return current, false, reason
	}
	return characters.Position{Town: room.Town, Area: room.Area, X: room.X, Y: room.Y}, true, ""
}
