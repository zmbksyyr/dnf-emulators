package catalog

import (
	"encoding/json"
	"fmt"
	"os"
	"sort"
	"strings"

	"dnflocal/internal/pvf"
)

// OdysseyRulePath is the current client's own Arad Odyssey rule file. Its
// contents are the only authority for odyssey levels, rewards and restrictions;
// nothing in this package invents a number that is not read from here.
const OdysseyRulePath = "contents/2026/aradodyssey/etc/aradodyssey.etc"

// Odyssey is the projection of OdysseyRulePath plus the odyssey dungeons the
// rule file names.
type Odyssey struct {
	Source                 pvf.ArchiveSnapshot
	AdventurerLevel        uint32
	MaxCreationCount       uint32
	MaxMonthlyCreation     uint32
	ConnectableChannelType []uint32
	QuestClear             []OdysseyQuestTier
	RemoveClearQuest       []uint32
	ShowQuest              []uint32
	BranchQuest            []OdysseyBranchTier
	BanTownArea            []OdysseyTownArea
	BanWorldMap            []uint32
	EnterableDungeon       []uint32
	DungeonByLevel         []OdysseyLevelDungeon
	GrowUpLevelOnClear     []OdysseyLevelDungeon
	CreateReward           []uint32
	LevelAction            []OdysseyLevelAction
	LevelReward            []OdysseyLevelReward
	CompleteReward         []uint32
	// RewardItems resolves every reward item the rule file names to its own
	// PVF script, so the server can place it on the page the client itself
	// would use instead of guessing a slot range. The map is keyed by item id
	// and covers the create, level and complete rewards.
	RewardItems map[uint32]OdysseyItem
	// Pending records the source items that could not be resolved, so a
	// partially projected catalog can never be mistaken for a complete one.
	Pending []string
}

// OdysseyItem is one reward item resolved against the current PVF: the script
// path, the kind its own [stackable type]/[equipment type] declares, and the
// stack limit when the item is stackable. StackLimit 0 means the source omits
// [stack limit], which the bag code treats as "no merge ceiling".
type OdysseyItem struct {
	Item       uint32
	Path       string
	Kind       string
	Stackable  bool
	StackLimit uint32
}

type OdysseyQuestTier struct {
	Level  uint32
	Quests []uint32
}

type OdysseyBranchTier struct {
	Level   uint32
	Quests  []OdysseyBranchQuest
	Pending []string
}

// OdysseyBranchQuest is one `[quest list by job]` triple: the job selector
// (source default -1), the quest, and the source's trailing flag.
type OdysseyBranchQuest struct {
	Job   int32
	Quest uint32
	Flag  int32
}

type OdysseyTownArea struct {
	Town int32
	Area int32
}

// OdysseyLevelDungeon carries the (level, dungeon) pairs that appear in both
// [dungeon list by level] and [grow up level on dungeon clear]; the same numbers
// are ordered (level, dungeon) in the first block and (dungeon, level) in the
// second, so both are stored here as named fields rather than one anonymous pair.
type OdysseyLevelDungeon struct {
	Level   uint32
	Dungeon uint32
}

type OdysseyLevelAction struct {
	Level   uint32
	Actions []string
}

type OdysseyLevelReward struct {
	Level uint32
	Item  uint32
}

// ImportOdyssey reads the rule file and the odyssey dungeons it names.
func ImportOdyssey(a *pvf.Archive) (Odyssey, error) {
	out := Odyssey{Source: a.Snapshot()}
	cells, err := a.Tokens(OdysseyRulePath)
	if err != nil {
		return out, err
	}
	top, sub := "", ""
	_ = sub
	for i := 0; i < len(cells); i++ {
		cell := cells[i]
		if cell.Type != 3 {
			continue
		}
		name := strings.ToLower(cell.Text)
		if strings.HasPrefix(name, "[/") {
			continue
		}
		if odysseyTopLevel(name) {
			top, sub = name, ""
			values := collectNumbers(cells, i+1)
			switch top {
			case "[adventurer level]", "[max creation count]", "[max monthly creation count]":
				if len(values) != 1 {
					out.Pending = append(out.Pending, fmt.Sprintf("%s without a single value", name))
					continue
				}
				switch top {
				case "[adventurer level]":
					out.AdventurerLevel = values[0]
				case "[max creation count]":
					out.MaxCreationCount = values[0]
				case "[max monthly creation count]":
					out.MaxMonthlyCreation = values[0]
				}
			case "[odyssey connectable channel type]":
				out.ConnectableChannelType = append(out.ConnectableChannelType, values...)
			case "[remove clear quest]":
				out.RemoveClearQuest = append(out.RemoveClearQuest, values...)
			case "[show quest]":
				out.ShowQuest = append(out.ShowQuest, values...)
			case "[ban world map]":
				out.BanWorldMap = append(out.BanWorldMap, values...)
			case "[enterable dungeon]":
				out.EnterableDungeon = append(out.EnterableDungeon, values...)
			case "[reward data]":
				out.CreateReward = append(out.CreateReward, values...)
			case "[reward]":
				out.CompleteReward = append(out.CompleteReward, values...)
			case "[ban town area]":
				if len(values)%2 != 0 {
					out.Pending = append(out.Pending, "[ban town area] has an odd value count")
					continue
				}
				for j := 0; j < len(values); j += 2 {
					out.BanTownArea = append(out.BanTownArea, OdysseyTownArea{Town: int32(values[j]), Area: int32(values[j+1])})
				}
			case "[dungeon list by level]":
				pairs, e := odysseyPairs(values, "[dungeon list by level]")
				if e != nil {
					out.Pending = append(out.Pending, e.Error())
					continue
				}
				for _, p := range pairs {
					out.DungeonByLevel = append(out.DungeonByLevel, OdysseyLevelDungeon{Level: p[0], Dungeon: p[1]})
				}
			case "[grow up level on dungeon clear]":
				pairs, e := odysseyPairs(values, "[grow up level on dungeon clear]")
				if e != nil {
					out.Pending = append(out.Pending, e.Error())
					continue
				}
				for _, p := range pairs {
					out.GrowUpLevelOnClear = append(out.GrowUpLevelOnClear, OdysseyLevelDungeon{Dungeon: p[0], Level: p[1]})
				}
			case "[reward info]":
				pairs, e := odysseyPairs(values, "[reward info]")
				if e != nil {
					out.Pending = append(out.Pending, e.Error())
					continue
				}
				for _, p := range pairs {
					out.LevelReward = append(out.LevelReward, OdysseyLevelReward{Level: p[0], Item: p[1]})
				}
			}
			continue
		}
		switch top {
		case "[quest clear]":
			if name != "[level]" {
				continue
			}
			values := collectNumbers(cells, i+1)
			if len(values) < 2 {
				out.Pending = append(out.Pending, "[quest clear] level without quests")
				continue
			}
			tier := OdysseyQuestTier{Level: values[0]}
			tier.Quests = append(tier.Quests, values[1:]...)
			out.QuestClear = append(out.QuestClear, tier)
		case "[branch quest]":
			if name != "[level]" {
				continue
			}
			values := collectNumbers(cells, i+1)
			if len(values) < 1 {
				out.Pending = append(out.Pending, "[branch quest] level without a value")
				continue
			}
			out.BranchQuest = append(out.BranchQuest, OdysseyBranchTier{Level: values[0]})
		case "[level action]":
			switch name {
			case "[action data]":
				values := collectNumbers(cells, i+1)
				if len(values) < 1 {
					out.Pending = append(out.Pending, "[action data] without a level")
					continue
				}
				action := OdysseyLevelAction{Level: values[0]}
				for j := i + 1; j < len(cells) && cells[j].Type != 3; j++ {
					if cells[j].Type == 6 && cells[j].Text != "" {
						action.Actions = append(action.Actions, cells[j].Text)
					}
				}
				out.LevelAction = append(out.LevelAction, action)
			}
		}
		_ = sub
	}
	// The branch block's `[quest list by job]` trips are attached to the tier
	// that precedes them; walk that block again now that the tiers exist.
	if err := odysseyAttachBranchQuests(cells, &out); err != nil {
		return out, err
	}
	sort.SliceStable(out.DungeonByLevel, func(i, j int) bool { return out.DungeonByLevel[i].Level < out.DungeonByLevel[j].Level })
	// The reward ids are only known once the whole rule file has been read, so
	// they are resolved against the item indices at the very end.
	if err := resolveOdysseyRewardItems(a, &out); err != nil {
		return out, err
	}
	return out, nil
}

func odysseyTopLevel(name string) bool {
	switch name {
	case "[condition]", "[adventurer level]", "[max creation count]", "[max monthly creation count]",
		"[odyssey connectable channel type]", "[quest clear]", "[remove clear quest]", "[show quest]",
		"[branch quest]", "[ban town area]", "[ban world map]", "[enterable dungeon]",
		"[dungeon list by level]", "[grow up level on dungeon clear]", "[create reward]", "[reward data]",
		"[level action]", "[reward info]", "[mail text]", "[reward]":
		return true
	}
	return false
}

func odysseyPairs(values []uint32, tag string) ([][2]uint32, error) {
	if len(values) == 0 || len(values)%2 != 0 {
		return nil, fmt.Errorf("%s has %d values", tag, len(values))
	}
	out := make([][2]uint32, 0, len(values)/2)
	for i := 0; i < len(values); i += 2 {
		out = append(out, [2]uint32{values[i], values[i+1]})
	}
	return out, nil
}

// odysseyAttachBranchQuests walks [branch quest] and pairs each [level] marker
// with the [quest list by job] triples that follow it.
func odysseyAttachBranchQuests(cells []pvf.Token, out *Odyssey) error {
	index := 0
	inBranch := false
	for i := 0; i < len(cells); i++ {
		cell := cells[i]
		if cell.Type != 3 {
			continue
		}
		name := strings.ToLower(cell.Text)
		switch {
		case name == "[branch quest]":
			inBranch = true
		case strings.HasPrefix(name, "[/branch quest]"):
			inBranch = false
		case inBranch && name == "[level]":
			values := collectNumbers(cells, i+1)
			if len(values) < 1 {
				return fmt.Errorf("branch quest level without a value")
			}
			for index < len(out.BranchQuest) && out.BranchQuest[index].Level != values[0] {
				index++
			}
			if index >= len(out.BranchQuest) {
				return fmt.Errorf("branch quest level %d was not projected", values[0])
			}
			continue
		case inBranch && name == "[quest list by job]":
			values := collectNumbers(cells, i+1)
			if len(values)%3 != 0 {
				return fmt.Errorf("branch quest list has %d values", len(values))
			}
			if index >= len(out.BranchQuest) {
				return fmt.Errorf("branch quest list without a level")
			}
			for j := 0; j < len(values); j += 3 {
				out.BranchQuest[index].Quests = append(out.BranchQuest[index].Quests, OdysseyBranchQuest{
					Job: int32(values[j]), Quest: values[j+1], Flag: int32(values[j+2]),
				})
			}
		}
	}
	return nil
}

// resolveOdysseyRewardItems reads each reward id's own PVF script and records
// the kind and stack limit it declares. Nothing here invents an item: an id
// that is in neither index is reported as pending, exactly like an unresolved
// dungeon.
func resolveOdysseyRewardItems(a *pvf.Archive, out *Odyssey) error {
	ids := map[uint32]bool{}
	for _, id := range out.CreateReward {
		ids[id] = true
	}
	for _, id := range out.CompleteReward {
		ids[id] = true
	}
	for _, entry := range out.LevelReward {
		ids[entry.Item] = true
	}
	if len(ids) == 0 {
		return nil
	}
	stackRows, e := a.Tokens("list/stackable.lst")
	if e != nil {
		return fmt.Errorf("odyssey rewards need the stackable index: %w", e)
	}
	stackables, e := IndexedPaths(stackRows)
	if e != nil {
		return fmt.Errorf("odyssey stackable index: %w", e)
	}
	equipRows, e := a.Tokens("list/equipment.lst")
	if e != nil {
		return fmt.Errorf("odyssey rewards need the equipment index: %w", e)
	}
	equipment, e := IndexedPaths(equipRows)
	if e != nil {
		return fmt.Errorf("odyssey equipment index: %w", e)
	}
	out.RewardItems = map[uint32]OdysseyItem{}
	var ordered []uint32
	for id := range ids {
		ordered = append(ordered, id)
	}
	sort.Slice(ordered, func(i, j int) bool { return ordered[i] < ordered[j] })
	for _, id := range ordered {
		if path, ok := stackables[id]; ok {
			script, e := ResolveScript(a, path)
			if e != nil {
				return e
			}
			kind := section(script.Cells, "[stackable type]")
			if len(kind) < 1 || kind[0].Type != 6 {
				return fmt.Errorf("odyssey reward %d at %s has no single [stackable type]", id, path)
			}
			var limit uint32
			if cells := section(script.Cells, "[stack limit]"); len(cells) >= 1 && cells[0].Type == 0 && cells[0].Value > 0 {
				limit = uint32(cells[0].Value)
			}
			out.RewardItems[id] = OdysseyItem{Item: id, Path: script.Path, Kind: kind[0].Text, Stackable: true, StackLimit: limit}
			continue
		}
		if path, ok := equipment[id]; ok {
			script, e := ResolveScript(a, path)
			if e != nil {
				return e
			}
			kind := section(script.Cells, "[equipment type]")
			if len(kind) < 1 || kind[0].Type != 6 {
				return fmt.Errorf("odyssey reward %d at %s has no single [equipment type]", id, path)
			}
			out.RewardItems[id] = OdysseyItem{Item: id, Path: script.Path, Kind: kind[0].Text}
			continue
		}
		out.Pending = append(out.Pending, fmt.Sprintf("odyssey reward %d is absent from the item indices", id))
	}
	return nil
}

func collectNumbers(cells []pvf.Token, start int) []uint32 {
	var values []uint32
	for i := start; i < len(cells) && cells[i].Type == 0; i++ {
		values = append(values, uint32(cells[i].Value))
	}
	return values
}

// OdysseyDungeonForLevel returns the source's dungeon for an exact level tier.
// A level the source does not list has no odyssey dungeon: the caller must not
// guess a neighbouring tier, because clearing a dungeon rewrites the level.
func (o Odyssey) OdysseyDungeonForLevel(level uint32) (uint32, bool) {
	for _, entry := range o.DungeonByLevel {
		if entry.Level == level {
			return entry.Dungeon, true
		}
	}
	return 0, false
}

// OdysseyLevelAfterClear returns the level the source grants for that dungeon.
func (o Odyssey) OdysseyLevelAfterClear(dungeon uint32) (uint32, bool) {
	for _, entry := range o.GrowUpLevelOnClear {
		if entry.Dungeon == dungeon {
			return entry.Level, true
		}
	}
	return 0, false
}

// OdysseyLevelReward returns the reward item tied to reaching that level.
func (o Odyssey) OdysseyRewardForLevel(level uint32) (uint32, bool) {
	for _, entry := range o.LevelReward {
		if entry.Level == level {
			return entry.Item, true
		}
	}
	return 0, false
}

// odysseyTierOf reports which entry of a (level, dungeon) or (dungeon, level)
// table matched, so restrictions can point back at the source line.
func (o Odyssey) odysseyTierOf(dungeon uint32) (OdysseyLevelDungeon, bool) {
	for _, entry := range o.DungeonByLevel {
		if entry.Dungeon == dungeon {
			return entry, true
		}
	}
	return OdysseyLevelDungeon{}, false
}

// IsOdysseyDungeon reports whether the source lists that dungeon as an odyssey
// tier (as opposed to a normal dungeon the mode merely allows).
func (o Odyssey) IsOdysseyDungeon(id uint32) bool {
	_, ok := o.odysseyTierOf(id)
	return ok
}

// OdysseyTownBanned reports whether an odyssey character is refused that town.
// The source writes -1 for "every area of this town".
func (o Odyssey) OdysseyTownBanned(town, area int32) bool {
	for _, entry := range o.BanTownArea {
		if entry.Town != town {
			continue
		}
		if entry.Area == -1 || entry.Area == area {
			return true
		}
	}
	return false
}

// OdysseyWorldMapBanned reports whether the world map number is refused.
func (o Odyssey) OdysseyWorldMapBanned(world int32) bool {
	for _, entry := range o.BanWorldMap {
		if int32(entry) == world {
			return true
		}
	}
	return false
}

func LoadOdyssey(path, checksum string) (Odyssey, error) {
	var out Odyssey
	b, e := os.ReadFile(path)
	if e != nil {
		return out, e
	}
	if e = json.Unmarshal(b, &out); e != nil {
		return out, e
	}
	if len(out.Source.Checksum) != 64 || len(out.DungeonByLevel) == 0 {
		return out, fmt.Errorf("invalid odyssey catalog")
	}
	if checksum != "" && out.Source.Checksum != checksum {
		return out, fmt.Errorf("odyssey catalog checksum %s does not match %s", out.Source.Checksum, checksum)
	}
	return out, nil
}

// ImportOdysseyDungeons projects the dungeons named by [dungeon list by level]
// out of the current archive, reusing the same maze/monster projection the
// quest dungeons use. Dungeons the source names but that cannot be resolved are
// reported instead of being silently dropped.
func ImportOdysseyDungeons(a *pvf.Archive, o Odyssey) (Dungeons, []string, error) {
	out := Dungeons{Source: a.Snapshot()}
	var pending []string
	raw, e := a.Tokens("list/dungeon.lst")
	if e != nil {
		return out, nil, e
	}
	paths, e := IndexedPaths(raw)
	if e != nil {
		return out, nil, e
	}
	raw, e = a.Tokens("list/map.lst")
	if e != nil {
		return out, nil, e
	}
	maps, e := IndexedPaths(raw)
	if e != nil {
		return out, nil, e
	}
	seen := map[uint32]bool{}
	for _, entry := range o.DungeonByLevel {
		if seen[entry.Dungeon] {
			continue
		}
		seen[entry.Dungeon] = true
		name, ok := paths[entry.Dungeon]
		if !ok {
			pending = append(pending, fmt.Sprintf("odyssey dungeon %d is absent from list/dungeon.lst", entry.Dungeon))
			continue
		}
		source, e := ResolveScript(a, name)
		if e != nil {
			pending = append(pending, fmt.Sprintf("odyssey dungeon %d source: %v", entry.Dungeon, e))
			continue
		}
		d, e := projectMaze(entry.Dungeon, source, false)
		if e != nil {
			pending = append(pending, fmt.Sprintf("odyssey dungeon %d maze: %v", entry.Dungeon, e))
			continue
		}
		d.MinimumLevel = entry.Level
		complete := true
		for j := range d.Rooms {
			r := &d.Rooms[j]
			r.Source, e = ResolveScript(a, maps[r.ID])
			if e == nil {
				r.Monsters, e = projectMonsters(r.Source, d.Basis)
			}
			if e != nil {
				pending = append(pending, fmt.Sprintf("odyssey dungeon %d map %d: %v", entry.Dungeon, r.ID, e))
				complete = false
				break
			}
		}
		if complete {
			out.Dungeons = append(out.Dungeons, d)
		}
	}
	if e = ImportAICharacters(a, &out); e != nil {
		pending = append(pending, fmt.Sprintf("odyssey AI characters: %v", e))
	}
	return out, pending, nil
}
