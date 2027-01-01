package dnfbridge

import (
	"fmt"
	"math"
	"strings"

	dnfdrops "longheng.io/server/internal/modules/dnf/drop"
	dnfpvf "longheng.io/server/internal/modules/dnf/pvf"
	"longheng.io/server/internal/modules/dnf/worldmap"
)

type currentRiftLootDefinition struct {
	Equipment        []uint32
	EquipmentWeights []uint32
	Pieces           []uint32
	EpicRate         float64
	MultiEpicCount   bool
	PVFEpicCounts    []privatePVFEpicCount
	RateSource       string
	FragmentCount    int
	// DungeonDifficulty 是进图难度（`runtime.Request.Difficulty`），深渊掉落热更的
	// 数量覆盖表按它取键（见 abyss_drop_hotconfig.go）。
	DungeonDifficulty int
	// DungeonID 是本定义所属副本 id（只有史诗之路/按副本 particular hell party 的
	// 冻结路径会写；0 = 未知）。`abyssDrop.perDungeon` 按它命中覆盖件数池。
	DungeonID int64
	// LastEpicPoolHit / LastEpicPoolCount 是**最近一次** selectItems 里按副本件数池
	// 的判定读数（事件对账用；只有 perDungeon 命中且池开启时才写）。
	LastEpicPoolHit   bool
	LastEpicPoolCount int
	DropCatalog       *pvfDungeonDropCatalog
	MonsterCatalog    *pvfDungeonMonsterCatalog
}

// PVF scopes separate item pools with [dungeon]/[index]/[item list]. Never
// borrow another dungeon's pool or synthesize an equipment/piece identifier.
func parseCurrentRiftLoot(text string) (currentRiftLootDefinition, error) {
	return parseCurrentParticularHellLoot(text, currentRiftDungeonID)
}

func parseCurrentParticularHellLoot(text string, dungeonID int64) (currentRiftLootDefinition, error) {
	doc, err := dnfpvf.Parse("etc/particularhellparty.etc", text)
	if err != nil {
		return currentRiftLootDefinition{}, err
	}
	rate, ok := doc.Number("inferno weapon creation rate")
	if !ok || math.IsNaN(rate) || math.IsInf(rate, 0) || rate < 0 || rate > 1 {
		return currentRiftLootDefinition{}, fmt.Errorf("rift epic probability unavailable")
	}
	definition := currentRiftLootDefinition{EpicRate: rate}
	index := int64(0)
	seen := map[uint32]bool{}
	for _, section := range doc.Sections {
		switch strings.ToLower(strings.TrimSpace(section.Name)) {
		case "index":
			index = 0
			for _, token := range dungeonPVFSectionTokens(doc, section) {
				if token.Kind == dnfpvf.TokenInt {
					index = token.Int
					break
				}
			}
		case "item list":
			if index != dungeonID {
				continue
			}
			for _, token := range dungeonPVFSectionTokens(doc, section) {
				if token.Kind != dnfpvf.TokenInt || token.Int <= 0 || token.Int > math.MaxUint32 {
					return definition, fmt.Errorf("invalid rift equipment pool")
				}
				id := uint32(token.Int)
				if !seen[id] {
					seen[id] = true
					definition.Equipment = append(definition.Equipment, id)
				}
			}
		}
	}
	if len(definition.Equipment) == 0 {
		return definition, fmt.Errorf("particular hell dungeon %d equipment pool missing", dungeonID)
	}
	return definition, nil
}

func (s *Service) prepareCurrentRiftLoot(difficulty byte) (*currentRiftLootDefinition, error) {
	s.initialEquipmentMu.Lock()
	archive, err := s.initialEquipmentArchiveLocked()
	s.initialEquipmentMu.Unlock()
	if err != nil {
		return nil, err
	}
	if archive == nil {
		return nil, fmt.Errorf("rift PVF archive unavailable")
	}
	text, _, err := readInitialPVFText(archive, "etc/particularhellparty.etc")
	if err != nil {
		return nil, err
	}
	definition, err := parseCurrentRiftLoot(text)
	if err != nil {
		return nil, err
	}
	definition.MultiEpicCount = true // Only the dungeon-316 preparation path.
	monsterCatalog, err := s.dungeonMonsterCatalog()
	if err != nil {
		return nil, err
	}
	dropCatalog, err := monsterCatalog.DropCatalog()
	if err != nil {
		return nil, err
	}
	config, err := dropCatalog.privatePVFDropConfig()
	if err != nil {
		return nil, err
	}
	if len(config.counts) == 0 {
		return nil, fmt.Errorf("PVF [%s] missing", privateDemonCountSection)
	}
	definition.PVFEpicCounts = config.counts
	definition.RateSource = hellPartyRewardDropInfoPath + " [" + privateDemonCountSection + "]"
	pieces, err := s.epicPieceCatalog()
	if err != nil || pieces == nil {
		return nil, fmt.Errorf("rift epic piece catalog unavailable: %w", err)
	}
	for _, id := range definition.Equipment {
		item, err := dropCatalog.ResolveItem(id)
		if err != nil {
			return nil, err
		}
		if item.Kind != dungeonDropItemEquipment {
			return nil, fmt.Errorf("rift pool %d is not equipment", id)
		}
		if piece, ok := pieces.pieceByOutput[id]; ok {
			if _, err := dropCatalog.ResolveItem(piece); err != nil {
				return nil, err
			}
			definition.Pieces = append(definition.Pieces, piece)
		}
	}
	if len(definition.Pieces) == 0 {
		return nil, fmt.Errorf("rift equipment pool has no real epic piece mapping")
	}
	amounts, err := abyssEpicFragmentAmountsFromEnv()
	if err != nil {
		return nil, err
	}
	definition.FragmentCount, _ = amounts.amountFor(int(difficulty), 'A')
	if definition.FragmentCount <= 0 {
		return nil, fmt.Errorf("rift fragment guarantee count invalid")
	}
	definition.DropCatalog, definition.MonsterCatalog = dropCatalog, monsterCatalog
	definition.DungeonDifficulty = int(difficulty)
	// 记下副本 id：结算时 `abyssDrop.perDungeon[<id>]` 按它命中覆盖件数池。
	definition.DungeonID = currentRiftDungeonID
	return &definition, nil
}

func (definition *currentRiftLootDefinition) selectItems(rng *currentDungeonDropLCG) []hellPartyRewardItem {
	// 深渊掉落热更（gm-config.json `abyssDrop`）：魔界裂缝的保底碎片数量同样走
	// 数量覆盖表 + 全局倍率。**进图时冻结的候选池不变**（这是本局的确定性来源），
	// 这里只按结算时的配置决定抽几个。见 abyss_drop_hotconfig.go。
	hot := gmLoadAbyssDropConfig()
	effective := hot.forDungeon(definition.DungeonID)
	fragmentCount := hot.applyFragmentCount(definition.FragmentCount, definition.DungeonDifficulty)
	items := make([]hellPartyRewardItem, 0, fragmentCount+abyssEpicCountMax)
	for i := 0; i < fragmentCount; i++ {
		items = append(items, hellPartyRewardItem{ItemID: definition.Pieces[rng.Next(len(definition.Pieces))], Amount: 1})
	}
	definition.LastEpicPoolHit = false
	definition.LastEpicPoolCount = 0
	epics := 0
	// 史诗之路（6063/6064/6065）命中 abyssDrop.perDungeon 时，史诗件数只由该副本
	// 件数池产出，不再叠加 PVF 原生概率；未命中 perDungeon 的副本保持原逻辑。
	if definition.DungeonID > 0 && effective.PerDungeonHit && effective.epicPoolActive() {
		multiplier := effective.EpicRoadMultiplier
		if multiplier < 1 {
			multiplier = 1
		}
		if multiplier > 10 {
			multiplier = 10
		}
		for i := 0; i < multiplier; i++ {
			hit, count := effective.rollEpicPool(rng)
			if hit && count > 0 {
				epics += count
				definition.LastEpicPoolHit = true
				definition.LastEpicPoolCount += count
			}
		}
	} else {
		roll := rng.Next(dnfdrops.EpicClearProbabilityBound)
		if definition.MultiEpicCount {
			for _, row := range definition.PVFEpicCounts {
				if roll < row.weight {
					epics = row.count
					break
				}
				roll -= row.weight
			}
		} else if float64(roll) < definition.EpicRate*1000000 {
			epics = 1
		}
	}
	for i := 0; i < epics; i++ {
		index := 0
		if len(definition.EquipmentWeights) == len(definition.Equipment) {
			total := uint32(0)
			for _, weight := range definition.EquipmentWeights {
				total += weight
			}
			roll := uint32(rng.Next(int(total)))
			for i, weight := range definition.EquipmentWeights {
				if roll < weight {
					index = i
					break
				}
				roll -= weight
			}
		} else {
			index = rng.Next(len(definition.Equipment))
		}
		items = append(items, hellPartyRewardItem{ItemID: definition.Equipment[index], Amount: 1})
	}
	return items
}

// Ordinary authoritative boss retirement calls this once. The existing room
// ledger rejects replayed deaths, and the normal ground-drop pickup owner
// credits the resulting pieces to the real epic book.
func (s *Service) planCurrentRiftBossDrops(session *gameSession, runtime *runtimeDungeonState, scene worldmap.DungeonRoomScene) ([]currentDungeonDeathDropWire, error) {
	definition := runtime.riftLoot
	if definition == nil {
		return nil, fmt.Errorf("rift loot was not frozen before admission")
	}
	visit, err := runtime.currentDungeonRoomVisit(scene)
	if err != nil {
		return nil, err
	}
	rng := newCurrentDungeonDropLCG(visit.DropRNG)
	var wires []currentDungeonDeathDropWire
	// These terminal bosses bypass the ordinary monster-drop pipeline. Epic
	// Road calls both pipelines, so its material roll stays in the ordinary one.
	var materialRules []dnfdrops.DungeonMaterialRule
	if s.currentRiftEntryEnabled(runtime.Dungeon.ID) || s.currentTimeRiftLootEnabled(runtime.Dungeon.ID) {
		special, err := currentDungeonSpecialDrops(definition.MonsterCatalog)
		if err != nil {
			return nil, err
		}
		materialRules = special.MaterialByDungeon[runtime.Dungeon.ID]
	}
	// 按副本覆盖读数（gm-config.json `abyssDrop.perDungeon`）：命中时本次史诗件数
	// 来自该副本的件数池（见 selectItems）；事件里带出生效值与判定结果。
	effective := gmLoadAbyssDropConfig().forDungeon(runtime.Dungeon.ID)
	for _, recipient := range partyDungeonDropRecipients(runtime, session.selectedCharacterID, currentSceneActorObjectKey(session.selectedCharacterID)) {
		selected := definition.selectItems(rng)
		// 此入口已由权威领主死亡触发；裂缝专用史诗奖励也保留耗疲劳领主的碳结晶体。
		if currentDungeonCarbonCrystalEligible(runtime, definition.DropCatalog) {
			selected = append(selected, hellPartyRewardItem{ItemID: currentDungeonCarbonCrystalItemID, Amount: 1})
		}
		materials, err := currentDungeonConfiguredMaterialItems(definition.DropCatalog, materialRules, 3, rng)
		if err != nil {
			return nil, err
		}
		for _, itemID := range materials {
			selected = append(selected, hellPartyRewardItem{ItemID: itemID, Amount: 1})
		}
		source := "rift"
		if runtime.epicEntry != nil {
			source = "epic_road"
		}
		memberWires, err := s.registerHellPartyRewardDrops(runtime, scene, hellPartyRewardRequest{abyssSource: source, dropCatalog: definition.DropCatalog, dungeonMonsterCatalog: definition.MonsterCatalog, rng: rng}, selected, recipient.ActorKey, recipient.CharacterID)
		visit.DropRNG = rng.Seed()
		if err != nil {
			return nil, err
		}
		wires = append(wires, memberWires...)
		s.logGameEvent(session, "game-rift-boss-loot-registered", "dungeon_id", runtime.Dungeon.ID, "recipient_char_id", recipient.CharacterID, "fragment_count", definition.FragmentCount, "epic_probability", definition.EpicRate, "probability_source", definition.RateSource, "multi_epic_count", definition.MultiEpicCount, "items", hellPartyRewardItemList(selected), "source", "particularhellparty_pool_and_epicpieceinfo_mapping",
			// 按副本件数池（`abyssDrop.perDungeon`）：未配置的副本恒为
			// per_dungeon=false / epic_pool_hit=false，读数与改动前一致。
			"abyss_drop_per_dungeon", effective.PerDungeonHit,
			"abyss_drop_epic_pool", effective.PerDungeonHit && effective.epicPoolActive(),
			"abyss_drop_epic_total_chance_ppm", effective.EpicTotalChancePpm,
			"abyss_drop_epic_count_weights", effective.epicCountWeightsText(),
			"abyss_drop_epic_pool_hit", definition.LastEpicPoolHit,
			"abyss_drop_epic_pool_count", definition.LastEpicPoolCount)
	}
	return wires, nil
}
