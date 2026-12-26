package tutorial

import (
	"context"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"encoding/binary"
	"fmt"
)

type Drop struct {
	Gold          uint32
	Map, Template uint32
	Collected     bool
	BagSlot       uint16
	SceneSlot     uint16
}

func (s *Session) allocateSceneDrop() (uint32, uint16, error) {
	if s.NextDrop == 0 {
		s.NextDrop = 8192
	}
	if s.NextSceneSlot == 0 {
		s.NextSceneSlot = 1
	}
	if s.NextSceneSlot > uint32(^uint16(0)) {
		return 0, 0, fmt.Errorf("scene drop slot range exhausted")
	}
	object := s.NextDrop
	slot := uint16(s.NextSceneSlot)
	s.NextDrop++
	s.NextSceneSlot++
	return object, slot, nil
}

func (s *Session) DeathPackets(entity uint16, request, empty []byte) ([]Packet, error) {
	body := empty
	var xpPacket []byte
	if s.Gameplay != nil {
		m := s.Room.Monsters[entity-4096]
		def := s.Gameplay.Monsters[m.Template]
		var templates []uint32
		if def.TutorialItem != 0 {
			templates = append(templates, def.TutorialItem)
		}
		// Old 1.1.0 consumes a monster's [item] block once through
		// DropSources.Monsters (weighted Choose in RollOrdinary / stage78 G3).
		// def.Drops is retained for catalog display only and must not be rolled
		// here, otherwise the same [item] block is settled twice.
		var scene []gamewire.SceneItem
		if s.Normal && len(request) >= 6 && binary.LittleEndian.Uint16(request[4:]) == s.Actor {
			rewards, e := s.Gameplay.RollMonsterRewardsInDungeonWithRandom(m, 0, !s.Dungeon.ExcludeGoldDrop, s.Dungeon, s.dropRandom)
			if e != nil {
				return nil, e
			}
			for _, reward := range rewards {
				if reward.Item != 0 {
					templates = append(templates, reward.Item)
					continue
				}
				if reward.Count == 0 {
					continue
				}
				object, sceneSlot, e := s.allocateSceneDrop()
				if e != nil {
					return nil, e
				}
				if s.Drops == nil {
					s.Drops = map[uint32]Drop{}
				}
				s.Drops[object] = Drop{Map: s.Room.ID, Gold: reward.Count, SceneSlot: sceneSlot}
				row := gamewire.SceneGoldRecord(sceneSlot, reward.Count)
				scene = append(scene, gamewire.SceneItem{Object: object, Owner: s.Actor, Record: row})
			}
		}
		for _, template := range templates {
			item, ok := s.Gameplay.Items[template]
			if !ok {
				return nil, fmt.Errorf("direct item definition missing")
			}
			object, sceneSlot, e := s.allocateSceneDrop()
			if e != nil {
				return nil, e
			}
			if s.Drops == nil {
				s.Drops = map[uint32]Drop{}
			}
			s.Drops[object] = Drop{Map: s.Room.ID, Template: item.ID, SceneSlot: sceneSlot}
			row := gamewire.EquipmentRecord(sceneSlot, item.ID, item.Durability)
			if item.Stackable {
				binary.LittleEndian.PutUint32(row[6:], 1)
			}
			scene = append(scene, gamewire.SceneItem{Object: object, Owner: s.Actor, Record: row})
		}
		if len(scene) > 0 {
			body = gamewire.MonsterDrops(entity, scene)
		}

		// Scene-script removals use killer ffff and do not pay combat experience.
		// A dungeon that declares [disable exp] pays none at all: the source uses
		// it on every odyssey tier, where the level is granted by the tier table
		// rather than by combat.
		if s.Store != nil && !s.Dungeon.NoExperience && len(request) >= 6 && binary.LittleEndian.Uint16(request[4:]) == s.Actor {
			delta, e := s.Gameplay.MonsterXP(m)
			if e != nil {
				return nil, e
			}
			total, _, e := s.Store.AddExperience(context.Background(), s.Role, fmt.Sprintf("death:%s:%d:%d", s.Run, s.Room.ID, entity), delta, s.Gameplay.Level)
			if e != nil {
				return nil, e
			}
			points, e := s.Store.RemainingSkillPoints(context.Background(), s.Role, s.Gameplay.Level(total), *s.Gameplay)
			if e != nil {
				return nil, e
			}
			xpPacket = gamewire.ExperiencePoints(s.Gameplay.Level(total), total, points)
		}
	}
	packets := []Packet{{"tutorial_death_ack", 1, 39, []byte{1}}, {"tutorial_scene_entity_retired", 0, 38, body}}
	if xpPacket != nil {
		packets = append(packets, Packet{"monster_experience", 0, 37, xpPacket})
	}
	return packets, nil
}

func (s *Session) Pickup(b []byte) ([]Packet, error) {
	if s.Store == nil || s.Gameplay == nil || !s.Active || len(b) < 21 || len(b) > 32 {
		return nil, fmt.Errorf("pickup without source session")
	}
	object := binary.LittleEndian.Uint32(b)
	drop, ok := s.Drops[object]
	if !ok || drop.Map != s.Room.ID {
		return nil, fmt.Errorf("unknown or stale scene drop")
	}
	if drop.Gold > 0 {
		if _, e := s.Store.CollectGold(context.Background(), s.Role, fmt.Sprintf("gold:%s:%d", s.Run, object), drop.Gold); e != nil {
			return nil, e
		}
		drop.Collected = true
		s.Drops[object] = drop
		// 【§8 防复发锁 / DNF-024】拾取金币只发ack + 当前逐成员NOTI39。
		// 绝不再紧跟op14钱包总额；那会覆盖本次差额并破坏头顶表现。
		return []Packet{
			{"gold_pickup_ack", 1, 43, []byte{1}},
			{"gold_pickup_completed", 0, 39, gamewire.GoldPickupNotice(object, s.Actor, drop.Gold)},
		}, nil
	}
	item, ok := s.Gameplay.Items[drop.Template]
	if !ok {
		return nil, fmt.Errorf("unknown source item")
	}
	packets := []Packet{{"tutorial_pickup_ack", 1, 43, []byte{1}}}
	if !drop.Collected {
		var stored characters.Item
		var e error
		origin := fmt.Sprintf("pickup:%s:%d", s.Run, object)
		if item.Stackable {
			// 落哪一页由物品自己的种类决定,和奖励/入库读同一份规则
			// (characters.StackableSlotRange 转发 catalog 的那一份)。这里不再
			// 只给 [material] 开小灶:多一种已取证的种类就自动跟着走。
			min, max, ok := characters.StackableSlotRange(item.Kind)
			if !ok {
				return nil, fmt.Errorf("picked drop %d kind %q has no sourced bag page", item.ID, item.Kind)
			}
			stored, e = s.Store.CollectStackable(context.Background(), s.Role, origin, item.ID, item.StackLimit, [2]uint16{min, max})
		} else {
			stored, e = s.Store.Collect(context.Background(), s.Role, origin, item.ID, item.Durability)
		}
		if e != nil {
			return nil, e
		}
		drop.Collected = true
		drop.BagSlot = stored.Slot
		s.Drops[object] = drop
		row := gamewire.StoredItemRecord(stored)
		packets = append(packets, Packet{"tutorial_bag_item", 0, 14, gamewire.ItemList(0, []gamewire.ItemRecord{row}, false)})
	}
	return append(packets, Packet{"tutorial_pickup_completed", 0, 39, gamewire.PickupNotice(object, s.Actor, drop.BagSlot)}), nil
}
