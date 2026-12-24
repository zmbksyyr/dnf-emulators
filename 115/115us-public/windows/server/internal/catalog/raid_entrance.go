package catalog

import (
	"dfolan/internal/catalog/pvf"
	"fmt"
	// >>> [115US-MOD:raid-entrance] 团本入口
	"log"
	"math"
	"strings"
	// <<< [115US-MOD:raid-entrance]
)

// RaidEntrance contains entry facts from the native content script. It does
// not imply that phase, boss or reward handling has been implemented.
type RaidEntrance struct {
	Path                              string
	MemberMax, StartMinimum, PartyMax uint32
	Waiting                           TownArea
	Bakal                             *BakalRaidRules
	// >>> [115US-MOD:raid-asrahan] 阿斯兰团本
	Delezie                           *DelezieRaidRules
	Asrahan                           *AsrahanRaidRules
	SourceRules                       *RaidSourceRules
	SourceRulesError                  string
	// <<< [115US-MOD:raid-asrahan]
}

// Only canonical scripts with a confirmed channel town are bound. Variants
// must not silently substitute their base raid's mechanics.
func ImportRaidEntrances(a *pvf.Archive, directory *ChannelDirectory) (map[uint32]RaidEntrance, error) {
	out := map[uint32]RaidEntrance{}
	if a == nil || directory == nil {
		return nil, fmt.Errorf("raid entrances: archive and channel directory required")
	}
	// >>> [115US-MOD:raid-asrahan] 阿斯兰团本
	paths := []string{"etc/raid/siroco/siroco.etc", "contents/2021/ozma_raid/etc/ozma.etc", "contents/2022/bakalraid/etc/bakal.etc", "contents/2024/asrahanraid/etc/asrahan.etc", "contents/2025/artificialgodraid/etc/artificialgod.etc", "contents/2025/delezie_of_plague/etc/delezieraid.normal.ctp"}
	// Legacy loaders remain for scripts without a symbol companion. Discover
	// newer ETC raids from the native directory rather than extend this list.
	discovered, err := discoverRaidETCScripts(a)
	if err != nil {
		return nil, err
	}
	seen := map[string]bool{}
	discoveredSources := map[string]bool{}
	for _, path := range paths {
		seen[path] = true
	}
	for _, path := range discovered {
		discoveredSources[path] = true
		if !seen[path] {
			paths = append(paths, path)
			seen[path] = true
		}
	}
	// <<< [115US-MOD:raid-asrahan]
	for _, path := range paths {
		if _, ok := a.FindFile(path); !ok {
			continue
		}
		// >>> [115US-MOD:raid-asrahan] 阿斯兰团本
		var ts []pvf.Token
		var explicitChannels []uint32
		var err error
		values := map[string][]uint32{}
		var compiled *pvf.CTPTable
		if strings.HasSuffix(path, ".ctp") {
			table, e := a.CTP(path)
			if e != nil {
				return nil, e
			}
			values, explicitChannels, err = raidCTPEntryValues(table)
			compiled = table
		} else {
			ts, err = a.Tokens(path)
		}
		// <<< [115US-MOD:raid-asrahan]
		if err != nil {
			return nil, err
		}
		// [115US-DEL:raid-asrahan] 删除上游代码: values := map[string][]uint32{}
		for i, t := range ts {
			switch t.Text {
			case "[RAID MEMBER MAX]", "[RAID START MINIMUM MEMBER]", "[RAID PARTY MAX]", "[WAITING ROOM]":
				n := 1
				if t.Text == "[WAITING ROOM]" {
					n = 2
				}
				if _, dup := values[t.Text]; dup {
					return nil, fmt.Errorf("%s: duplicate %s", path, t.Text)
				}
				for j := 1; j <= n; j++ {
					if i+j >= len(ts) || ts[i+j].Type != 0 || ts[i+j].Value < 0 {
						return nil, fmt.Errorf("%s: invalid %s", path, t.Text)
					}
					values[t.Text] = append(values[t.Text], uint32(ts[i+j].Value))
				}
			}
		}
		if len(values["[WAITING ROOM]"]) != 2 || len(values["[RAID MEMBER MAX]"]) != 1 || len(values["[RAID START MINIMUM MEMBER]"]) != 1 || len(values["[RAID PARTY MAX]"]) != 1 {
			return nil, fmt.Errorf("%s: incomplete raid entry rules", path)
		}
		r := RaidEntrance{Path: path, MemberMax: values["[RAID MEMBER MAX]"][0], StartMinimum: values["[RAID START MINIMUM MEMBER]"][0], PartyMax: values["[RAID PARTY MAX]"][0]}
		if r.MemberMax == 0 || r.MemberMax > 255 || r.StartMinimum == 0 || r.StartMinimum > r.MemberMax || r.PartyMax == 0 {
			return nil, fmt.Errorf("%s: invalid raid limits", path)
		}
		loc := values["[WAITING ROOM]"]
		var matched []uint32
		for _, kind := range directory.Types() {
			attr, _ := directory.Attributes(kind)
			// >>> [115US-MOD:raid-entrance] 团本入口
			if raidEntryMatchesChannel(kind, attr, loc[0], explicitChannels) {
			// <<< [115US-MOD:raid-entrance]
				matched = append(matched, kind)
			}
		}
		if len(matched) == 0 {
			continue
		}
		waiting, err := ImportTownArea(a, loc[0], loc[1])
		if err != nil {
			return nil, fmt.Errorf("%s: %w", path, err)
		}
		if len(waiting.Walkable) == 0 {
			return nil, fmt.Errorf("%s: empty waiting room", path)
		}
		r.Waiting = waiting
		if path == "contents/2022/bakalraid/etc/bakal.etc" {
			r.Bakal, err = ImportBakalRaid(a)
			if err != nil {
				return nil, fmt.Errorf("%s: %w", path, err)
			}
		}
		// >>> [115US-MOD:raid-asrahan] 阿斯兰团本
		if compiled != nil {
			r.Delezie, err = importDelezieRaidRules(a, compiled)
			if err != nil {
				// Deep rules are an enhancement only. Production PVF variants
				// (e.g. live 2024+ scripts) may exceed the parser; the generic
				// entrance above stays authoritative, so skip instead of
				// blocking startup.
				log.Printf("raid entrance %s: deep rules skipped: %v", path, err)
				err = nil
			}
		}
		if path == "contents/2024/asrahanraid/etc/asrahan.etc" {
			r.Asrahan, err = importAsrahanRaidRules(a, path)
			if err != nil {
				// See the Delezie branch above: skip deep rules, keep the
				// generic entrance binding, never block startup.
				log.Printf("raid entrance %s: deep rules skipped: %v", path, err)
				err = nil
			}
		}
		// <<< [115US-MOD:raid-asrahan]
		if discoveredSources[path] && r.Bakal == nil && compiled == nil {
			rewardSource, sourceErr := ResolveScript(a, delezieRewardPath)
			if sourceErr == nil {
				r.SourceRules, sourceErr = importRaidSourceRules(a, path, rewardSource)
			}
			if sourceErr != nil {
				// Preserve entrance availability but expose the exact blocker.
				// No incomplete source rules are published to an executor.
				r.SourceRules = nil
				r.SourceRulesError = sourceErr.Error()
				log.Printf("raid source rules %s: unavailable: %v", path, sourceErr)
			}
		}
		for _, kind := range matched {
			if _, dup := out[kind]; dup {
				return nil, fmt.Errorf("ambiguous raid entry for channel %d", kind)
			}
			bound := r
			// Only the normal channel uses the imported opening behavior.
			// Hard mode has a separate initialization in the same script.
			if kind != 82 {
				bound.Bakal = nil
			}
			out[kind] = bound
		}
	}
	return out, nil
}
// >>> [115US-MOD:raid-delezie] 德莱兹团本

// Delezie's common entry header is in the base CTP, while single/match/hard
// tables contain separate phase trees. Import only the top-level entry facts;
// never merge those trees into Bakal rules. Channel IDs come from the base
// table's native raid-list difficulty records, not from the town alone.
func raidCTPEntryValues(table *pvf.CTPTable) (map[string][]uint32, []uint32, error) {
	values := map[string][]uint32{}
	var channels []uint32
	for _, row := range table.Records {
		n := 0
		if row.Parent == -1 {
			switch row.Name {
			case "[RAID MEMBER MAX]", "[RAID START MINIMUM MEMBER]", "[RAID PARTY MAX]":
				n = 1
			case "[WAITING ROOM]", "[RECRUITING ROOM]":
				n = 2
			}
		}
		channelRow := row.Name == "[CHANNEL TYPE]" && row.Parent >= 0 && row.Parent < len(table.Records)
		if channelRow {
			parent := table.Records[row.Parent]
			channelRow = parent.Name == "[INFO]" && parent.Parent >= 0 && parent.Parent < len(table.Records) && table.Records[parent.Parent].Name == "[RAID LIST WINDOW DIFFICULTY INFO]"
		}
		if channelRow {
			n = 1
		}
		if n == 0 {
			continue
		}
		if len(row.Cells) != n {
			return nil, nil, fmt.Errorf("%s: invalid %s cell count", table.Path, row.Name)
		}
		var numbers []uint32
		for _, cell := range row.Cells {
			v := cell.Float
			if cell.Kind != "float" || math.IsNaN(v) || math.IsInf(v, 0) || v < 0 || v > math.MaxUint32 || math.Trunc(v) != v {
				return nil, nil, fmt.Errorf("%s: invalid %s integer", table.Path, row.Name)
			}
			numbers = append(numbers, uint32(v))
		}
		if channelRow {
			if numbers[0] == 0 || numbers[0] > 255 {
				return nil, nil, fmt.Errorf("%s: invalid native channel type", table.Path)
			}
			channels = append(channels, numbers[0])
			continue
		}
		if _, dup := values[row.Name]; dup {
			return nil, nil, fmt.Errorf("%s: duplicate %s", table.Path, row.Name)
		}
		values[row.Name] = numbers
	}
	if len(channels) == 0 {
		return nil, nil, fmt.Errorf("%s: no native raid-list channel bindings", table.Path)
	}
	return values, channels, nil
}
// <<< [115US-MOD:raid-delezie]
