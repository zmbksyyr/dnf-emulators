package main

import (
	"bytes"
	"sort"
	"strconv"
	"strings"
)

// channelOpenEvents565ByType maps a channel-script entry type to the N108
// active-event ids that open it in the official 56.5.15.0 client. Values were
// read read-only from the client's inner PVF (checksum df06c8ca…):
//   - etc/cs_channeldetails.cos [Channel Info] blocks: [type] -> [open event]
//   - contents/system/legionsystem/legionsystem.cos: ENABLE_CHANNEL_TAB_EVENT_ID
//
// (e.g. 76/78 ozma -> 482, 81 ispins -> 776, 82 bakal -> 641, 111 inae -> 812,
// 112/120 delezie -> 899, 121/126 michaela -> 689, 99 venus -> 627.)
var channelOpenEvents565ByType = map[int][]uint16{
	45:  {2449}, // fiendwar
	50:  {414},  // prey raid
	67:  {462},  // siroco raid
	68:  {462},  // siroco guide
	76:  {482},  // ozma raid
	78:  {482},  // ozma guide
	81:  {776},  // ispins legion
	82:  {641},  // bakal raid
	83:  {640},  // pre bakal
	84:  {621},  // myres legion
	85:  {623},  // cs_channeldetails type 85
	86:  {622},  // cs_channeldetails type 86
	91:  {642},  // duskyisland legion
	92:  {590},  // pre asrahan
	93:  {626},  // asrahan raid
	96:  {680},  // foa legion (normal); hard is added by tag below
	98:  {977},  // nabel raid
	99:  {627},  // venus legion
	107: {977},  // nabel match
	111: {812},  // inae dusk war raid
	112: {899},  // delezie raid
	114: {2746}, // cs_channeldetails type 114
	119: {1007}, // apocalypse (also added by tag below)
	120: {899},  // delezie raid match
	121: {689},  // michaela raid
	126: {689},  // michaela match
}

// channelOpenEvents565 returns the sorted, de-duplicated N108 event ids for the
// channel types actually present in the given msg10 script. Only types defined
// in channelOpenEvents565ByType contribute; ordinary channels (type 22 etc.)
// are not event-gated.
func channelOpenEvents565(script []byte) []uint16 {
	seen := map[uint16]bool{}
	for _, line := range bytes.Split(script, []byte("\n")) {
		parts := bytes.Split(line, []byte("`"))
		if len(parts) < 4 {
			continue
		}
		typ, err := strconv.Atoi(strings.TrimSpace(string(parts[2])))
		if err != nil {
			continue
		}
		tag := strings.TrimSpace(string(parts[3]))
		for _, id := range channelOpenEvents565ByType[typ] {
			seen[id] = true
		}
		switch tag {
		case "[foa_legion]":
			// PvfLegionCatalog: ForestOfAwakeningNormal/Hard -> 680 and 681.
			seen[680] = true
			seen[681] = true
		case "[apocalypse]":
			// ENABLE_CHANNEL_TAB_EVENT_ID for the weekly apocalypse legion.
			seen[1007] = true
		}
	}
	out := make([]uint16, 0, len(seen))
	for id := range seen {
		out = append(out, id)
	}
	sort.Slice(out, func(i, j int) bool { return out[i] < out[j] })
	return out
}
