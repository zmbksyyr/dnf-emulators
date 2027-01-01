package dnfbridge

import (
	"fmt"
	"strconv"
	"strings"

	"longheng.io/server/internal/modules/dnf/dnfenum"
	"longheng.io/server/internal/modules/dnf/worldmap"
)

// afterDungeonMonsterDeathRequest 是挂在 gameplay 模块入口的"死亡后置钩子"：
// 新版上游把死亡处理重构成 gameplay module，handleDungeonMonsterDeathRequest
// 内部有多处提前 return，挂在函数尾部的奖励逻辑可能永远不执行；
// 模块入口是唯一必然经过的位置。
//
// 本钩子只处理史诗之路（如欲望之森 6065）的 boss 房，每把每角色结算一次。
func (s *Service) afterDungeonMonsterDeathRequest(session *gameSession, body []byte) {
	defer pluginRecover("epic_road_after_death")
	if s == nil || session == nil || len(body) == 0 {
		return
	}
	runtime := session.dungeon.runtime
	if runtime == nil || runtime.Session == nil {
		return
	}
	request, err := s.decodeCurrentDungeonMonsterDeath(body)
	if err != nil {
		return
	}
	scene := runtime.Session.Snapshot().Scene
	epicEnabled := s.currentEpicRoadLootEnabled(runtime.Dungeon.ID)
	target, defeated := runtime.Room.DefeatedDeathTarget(request.RuntimeObjectKey)
	bossRoom := false
	if epicEnabled {
		bossRoom = currentDungeonRoomIsBossRoom(runtime, scene)
	}
	claimed := false
	if epicEnabled && defeated && bossRoom && pluginEnabled("epic_road") {
		claimed = runtime.claimEpicRoadSettlement(session.selectedCharacterID)
	}
	s.logGameEvent(session, "game-epic-road-hook-entry",
		"dungeon_id", runtime.Dungeon.ID,
		"room", scene.Coordinate.String(),
		"epic_road_enabled", epicEnabled,
		"defeated", defeated,
		"boss_room", bossRoom,
		"claimed", claimed,
		"plugin_enabled", pluginEnabled("epic_road"),
		"rift_loot_ready", runtime.riftLoot != nil)
	if !epicEnabled || !defeated || !bossRoom || !claimed {
		return
	}
	if runtime.riftLoot == nil {
		prepared, prepareErr := s.prepareCurrentEpicRoadLoot(runtime.Dungeon.ID)
		if prepareErr != nil {
			s.logGameEvent(session, "game-epic-road-boss-reward-deferred",
				"dungeon_id", runtime.Dungeon.ID,
				"room", scene.Coordinate.String(),
				"prepare_error", prepareErr)
			return
		}
		runtime.riftLoot = prepared
	}
	drops, dropErr := s.planEpicRoadEpicDrops(session, runtime, scene)
	if dropErr != nil {
		s.logGameEvent(session, "game-epic-road-boss-reward-deferred",
			"dungeon_id", runtime.Dungeon.ID,
			"room", scene.Coordinate.String(),
			"error", dropErr)
		return
	}
	if len(drops) == 0 {
		s.logGameEvent(session, "game-epic-road-boss-reward-deferred",
			"dungeon_id", runtime.Dungeon.ID,
			"room", scene.Coordinate.String(),
			"note", "pool produced no drops")
		return
	}
	responseBody, buildErr := buildCurrentDungeonDeathNotificationBodyWithDrops(
		target.ObjectKey,
		target.ResponseKind,
		drops,
	)
	if buildErr != nil {
		return
	}
	_ = s.sendGameUpperRawClass(session, uint16(dnfenum.CmdPacketNotifyDieMonster), responseBody, 0)
	s.logGameEvent(session, "game-epic-road-entry-check",
		"dungeon_id", runtime.Dungeon.ID,
		"room", scene.Coordinate.String(),
		"drops", len(drops),
		"source", "module_after_death_hook")
}

// planEpicRoadEpicDrops 只产出**史诗品质**装备：按 perDungeon 件数池抽 1~4 件，
// 从 particularhellparty 装备池里只挑 rarity=4 的条目（避免掉成蓝装/白装）。
func (s *Service) planEpicRoadEpicDrops(session *gameSession, runtime *runtimeDungeonState, scene worldmap.DungeonRoomScene) ([]currentDungeonDeathDropWire, error) {
	definition := runtime.riftLoot
	if definition == nil {
		return nil, errDungeonWorldMapUnavailable
	}
	visit, err := runtime.currentDungeonRoomVisit(scene)
	if err != nil {
		return nil, err
	}
	rng := newCurrentDungeonDropLCG(visit.DropRNG)
	hot := gmLoadAbyssDropConfig().forDungeon(runtime.Dungeon.ID)
	hit, count := hot.rollEpicPool(rng)
	if !hit || count <= 0 {
		visit.DropRNG = rng.Seed()
		return nil, nil
	}
	epicPool := make([]uint32, 0, len(definition.Equipment))
	for _, itemID := range definition.Equipment {
		item, resolveErr := s.currentPVFDefinitionForItem(definition.DropCatalog, itemID)
		if resolveErr != nil {
			continue
		}
		if item.Rarity == 4 {
			epicPool = append(epicPool, itemID)
		}
	}
	if len(epicPool) == 0 {
		return nil, fmt.Errorf("epic road epic pool empty: dungeon=%d", runtime.Dungeon.ID)
	}
	selected := make([]hellPartyRewardItem, 0, count)
	for i := 0; i < count; i++ {
		selected = append(selected, hellPartyRewardItem{ItemID: epicPool[rng.Next(len(epicPool))], Amount: 1})
	}
	request := hellPartyRewardRequest{
		abyssSource:           "epic_road",
		DungeonID:             runtime.Dungeon.ID,
		dropCatalog:           definition.DropCatalog,
		dungeonMonsterCatalog: definition.MonsterCatalog,
		rng:                   rng,
	}
	actorKey := currentSceneActorObjectKey(session.selectedCharacterID)
	wires, err := s.registerHellPartyRewardDrops(runtime, scene, request, selected, actorKey, session.selectedCharacterID)
	visit.DropRNG = rng.Seed()
	if err != nil {
		return nil, err
	}
	return wires, nil
}

func (s *Service) planEpicRoadDeathDropsIfDue(session *gameSession, runtime *runtimeDungeonState, scene worldmap.DungeonRoomScene) []currentDungeonDeathDropWire {
	defer pluginRecover("epic_road_death_drops")
	if s == nil || session == nil || runtime == nil || runtime.Session == nil {
		return nil
	}
	if !pluginEnabled("epic_road") || !s.currentEpicRoadLootEnabled(runtime.Dungeon.ID) {
		return nil
	}
	if !currentDungeonRoomIsBossRoom(runtime, scene) {
		return nil
	}
	if !runtime.claimEpicRoadSettlement(session.selectedCharacterID) {
		return nil
	}
	if runtime.riftLoot == nil {
		prepared, err := s.prepareCurrentEpicRoadLoot(runtime.Dungeon.ID)
		if err != nil {
			return nil
		}
		runtime.riftLoot = prepared
	}
	drops, err := s.planEpicRoadEpicDrops(session, runtime, scene)
	if err != nil {
		s.logGameEvent(session, "game-epic-road-boss-reward-deferred", "dungeon_id", runtime.Dungeon.ID, "error", err)
		return nil
	}
	if len(drops) > 0 {
		s.logGameEvent(session, "game-epic-road-entry-check", "dungeon_id", runtime.Dungeon.ID, "drops", len(drops), "source", "merged_into_death_packet")
	}
	return drops
}

// suppressNativeEpicForEpicRoad 在史诗之路副本、件数池开启时，把原生 rarity4 改成 rarity5，
// 让史诗只由件数池产出（严格 1~4 件）。
func (s *Service) suppressNativeEpicForEpicRoad(runtime *runtimeDungeonState, rarity int64) int64 {
	if s == nil || runtime == nil {
		return rarity
	}
	if !s.currentEpicRoadLootEnabled(runtime.Dungeon.ID) {
		return rarity
	}
	if !pluginEnabled("epic_road") {
		return rarity
	}
	hot := gmLoadAbyssDropConfig().forDungeon(runtime.Dungeon.ID)
	if !hot.epicPoolActive() {
		return rarity
	}
	if rarity == 4 {
		return 5
	}
	return rarity
}

// appendEpicRoadPoolWiresIfDue 在普通掉落结果上追加一次件数池掉落（每把每角色一次）。
func (s *Service) appendEpicRoadPoolWiresIfDue(runtime *runtimeDungeonState, wires []currentDungeonDeathDropWire, characterID uint16) []currentDungeonDeathDropWire {
	defer pluginRecover("epic_road_pool_wires")
	if s == nil || runtime == nil || runtime.Session == nil {
		return wires
	}
	if !pluginEnabled("epic_road") {
		s.logGameEvent(nil, "game-epic-road-skip", "dungeon_id", runtime.Dungeon.ID, "reason", "plugin_disabled")
		return wires
	}
	if !s.currentEpicRoadLootEnabled(runtime.Dungeon.ID) {
		s.logGameEvent(nil, "game-epic-road-skip", "dungeon_id", runtime.Dungeon.ID, "reason", "not_epic_road_dungeon")
		return wires
	}
	scene := runtime.Session.Snapshot().Scene
	if !currentDungeonRoomIsBossRoom(runtime, scene) {
		s.logGameEvent(nil, "game-epic-road-skip",
			"dungeon_id", runtime.Dungeon.ID,
			"reason", "not_boss_room",
			"room_x", scene.Coordinate.X, "room_y", scene.Coordinate.Y,
			"maze_index", runtime.MazeIndex)
		return wires
	}
	if characterID == 0 {
		if parsed, parseErr := strconv.ParseUint(strings.TrimSpace(runtime.Character.CharacterID), 10, 16); parseErr == nil {
			characterID = uint16(parsed)
		}
	}
	if characterID == 0 {
		s.logGameEvent(nil, "game-epic-road-skip", "dungeon_id", runtime.Dungeon.ID, "reason", "character_unknown")
		return wires
	}
	if !runtime.claimEpicRoadSettlement(characterID) {
		s.logGameEvent(nil, "game-epic-road-skip", "dungeon_id", runtime.Dungeon.ID, "reason", "already_claimed", "char_id", characterID)
		return wires
	}
	charID := uint64(characterID)
	if runtime.riftLoot == nil {
		prepared, prepareErr := s.prepareCurrentEpicRoadLoot(runtime.Dungeon.ID)
		if prepareErr != nil {
			return wires
		}
		runtime.riftLoot = prepared
	}
	visit, visitErr := runtime.currentDungeonRoomVisit(scene)
	if visitErr != nil {
		return wires
	}
	rng := newCurrentDungeonDropLCG(visit.DropRNG)
	hot := gmLoadAbyssDropConfig().forDungeon(runtime.Dungeon.ID)
	multiplier := hot.EpicRoadMultiplier
	if multiplier < 1 {
		multiplier = 1
	}
	if multiplier > 10 {
		multiplier = 10
	}
	totalCount := 0
	for i := 0; i < multiplier; i++ {
		hit, count := hot.rollEpicPool(rng)
		if hit && count > 0 {
			totalCount += count
		}
	}
	if totalCount <= 0 {
		visit.DropRNG = rng.Seed()
		return wires
	}
	count := totalCount
	definition := runtime.riftLoot
	epicPool := make([]uint32, 0, len(definition.Equipment))
	for _, itemID := range definition.Equipment {
		item, resolveErr := s.currentPVFDefinitionForItem(definition.DropCatalog, itemID)
		if resolveErr == nil && item.Rarity == 4 {
			epicPool = append(epicPool, itemID)
		}
	}
	if len(epicPool) == 0 {
		return wires
	}
	selected := make([]hellPartyRewardItem, 0, count)
	for i := 0; i < count; i++ {
		selected = append(selected, hellPartyRewardItem{ItemID: epicPool[rng.Next(len(epicPool))], Amount: 1})
	}
	request := hellPartyRewardRequest{
		abyssSource:           "epic_road",
		DungeonID:             runtime.Dungeon.ID,
		dropCatalog:           definition.DropCatalog,
		dungeonMonsterCatalog: definition.MonsterCatalog,
		rng:                   rng,
	}
	actorKey := currentSceneActorObjectKey(uint16(charID))
	poolWires, registerErr := s.registerHellPartyRewardDrops(runtime, scene, request, selected, actorKey, uint16(charID))
	visit.DropRNG = rng.Seed()
	if registerErr != nil {
		return wires
	}
	s.logGameEvent(nil, "game-epic-road-entry-check",
		"dungeon_id", runtime.Dungeon.ID,
		"drops", len(poolWires),
		"source", "merged_into_normal_drop_packet")
	return append(wires, poolWires...)
}
