// Package tutorial owns the source-defined first dungeon session.
package tutorial

import (
	"context"
	"crypto/rand"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"encoding/binary"
	"fmt"
	"time"
)

type Packet struct {
	Name string
	Kind byte
	ID   uint16
	Body []byte
}
type Session struct {
	QuestPreviewExperience uint32
	QuestExperiencePreview func(uint16) (uint32, error)
	CardTemplate           uint32
	CardGold               uint32
	CardClaimed            bool
	StartedAt              time.Time
	ResultPackets          []Packet
	CardPhase              byte
	Route                  catalog.Tutorial
	Dungeon                catalog.Dungeon
	Actor                  uint16
	FatigueLimit           uint16
	FatigueUsed            uint16
	Gate                   bool
	Active                 bool
	Graduated              bool
	Normal                 bool
	Completed              bool
	BossTarget             uint16
	BossCheckRequested     bool
	RoomDead               map[uint32]map[uint16]bool
	Loaded                 bool
	Room                   catalog.Room
	Dead                   map[uint16]bool
	Store                  *characters.Store
	Role                   int64
	Gameplay               *catalog.Gameplay
	RandomOptions          *catalog.RandomOptionCatalog
	dropRandom             catalog.OrdinaryRandom
	Run                    string
	Drops                  map[uint32]Drop
	NextDrop               uint32
	NextSceneSlot          uint32
	OnClear                func(uint32) error
	LastDiscardRequest     string
	LastDiscardPackets     []Packet
}

func NewQuestDungeon(d catalog.Dungeon, actor uint16) (*Session, error) {
	for _, r := range d.Rooms {
		if [2]byte{r.X, r.Y} == d.Start {
			return &Session{Route: catalog.Tutorial{Dungeon: d.ID}, Dungeon: d, Actor: actor, Room: r, Normal: true, Gate: true}, nil
		}
	}
	return nil, fmt.Errorf("quest dungeon start room absent")
}

func New(c catalog.Starter, d catalog.Dungeons, job byte, actor uint16) (*Session, error) {
	p, e := c.Profession(job)
	if e != nil {
		return nil, e
	}
	route, e := c.TutorialFor(p.Job, 0)
	if e != nil {
		return nil, e
	}
	def, e := d.Find(route.Dungeon)
	if e != nil {
		return nil, e
	}
	for _, r := range def.Rooms {
		if [2]byte{r.X, r.Y} == def.Start {
			return &Session{Route: route, Dungeon: def, Actor: actor, Room: r}, nil
		}
	}
	return nil, fmt.Errorf("source tutorial start room absent")
}
func (s *Session) Handle(id uint16, b []byte) ([]Packet, error) {
	if s.Graduated && (id == 15 || id == 16) {
		return nil, fmt.Errorf("tutorial already completed for this role")
	}
	switch id {
	case 15:
		if len(b) != 8 || binary.LittleEndian.Uint32(b) != s.Route.Dungeon || binary.LittleEndian.Uint32(b[4:]) != 0 {
			return nil, fmt.Errorf("not this character's tutorial gate")
		}
		s.Gate = true
		// Current CN 14575a640 consumes 45 bytes for the empty solo
		// preparation shape (the older DFO fixture consumes 36).
		return []Packet{{"tutorial_gate_ack", 1, 15, []byte{1}}, {"tutorial_preparation", 0, 27, make([]byte, 45)}}, nil
	case 16:
		if !s.Gate || s.Active || len(b) != 32 || binary.LittleEndian.Uint32(b) != s.Route.Dungeon {
			return nil, fmt.Errorf("invalid tutorial selection")
		}
		//1470e66ea writes the accepted quest u32 at byte16 for a story
		// selection. Auto tutorial selection instead has zero there.
		if s.Normal && binary.LittleEndian.Uint32(b[16:]) != uint32(s.Dungeon.QuestID) {
			return nil, fmt.Errorf("selected quest does not match source maze")
		}
		// Current supported mode: normal difficulty, no party/extra modifiers.
		for i, v := range b[4:] {
			at := i + 4
			if s.Normal && at >= 16 && at < 20 {
				continue
			}
			if at == 9 || at == 10 {
				if v != 255 {
					return nil, fmt.Errorf("tutorial party is unsupported")
				}
			} else if v != 0 {
				return nil, fmt.Errorf("unsupported dungeon selection option at %d", at)
			}
		}
		started, e := s.Start()
		if e != nil {
			return nil, e
		}
		return append([]Packet{{"tutorial_select_ack", 1, 16, []byte{1}}}, started...), nil
	case 37:
		if !s.Active || len(b) != 16 {
			return nil, fmt.Errorf("unexpected dungeon loading record")
		}
		for _, v := range b {
			if v != 0 {
				return nil, fmt.Errorf("unknown dungeon loading option")
			}
		}
		if s.Store != nil && !s.Normal {
			if e := s.Store.SaveTutorialRoom(context.Background(), s.Role, s.Gameplay.Source.Checksum, s.Room.ID); e != nil {
				return nil, e
			}
		}
		s.Loaded = true
		state := binary.LittleEndian.AppendUint16([]byte{1}, s.Actor)
		state = append(state, 1)
		return []Packet{{"tutorial_loading_ack", 1, 37, []byte{1}}, {"tutorial_actor_state", 0, 3, state}, {"tutorial_loaded", 0, 30, make([]byte, 5)}}, nil
	case 191:
		// The current PVF story maps use request type 3 for the resume edge
		// (observed on 100008694).  It is a valid source state, not malformed
		// padding; rejecting it leaves the client on a black cinematic screen.
		if !s.Active || len(b) != 16 || b[0] > 1 || b[1] > 3 {
			return nil, fmt.Errorf("invalid story pause request")
		}
		for _, v := range b[2:] {
			if v != 0 {
				return nil, fmt.Errorf("unknown story pause tail")
			}
		}
		body := binary.LittleEndian.AppendUint16(nil, s.Actor)
		body = append(body, b[0], b[1])
		packets := []Packet{{"tutorial_story_pause", 0, 170, body}}
		// Current layered story maps use state=1/type=3 as the resume edge.
		// The EXE accepts CMD170 but keeps the scene controller paused until the
		// matching 4-byte actor-state notification arrives.  Without it the
		// screen stays black and no further room request is emitted.
		if b[1] == 3 {
			state := binary.LittleEndian.AppendUint16([]byte{1}, s.Actor)
			state = append(state, 1)
			packets = append(packets, Packet{"tutorial_story_resume_state", 0, 3, state})
		}
		return packets, nil
	case 39:
		if !s.Active || !s.Loaded || len(b) < 64 || len(b) > 4096 {
			return nil, fmt.Errorf("invalid tutorial scene death record")
		}
		entity := binary.LittleEndian.Uint32(b)
		if entity >= 12288 && entity-12288 < uint32(len(s.Room.AICharacters)) {
			if s.Dead == nil {
				s.Dead = map[uint16]bool{}
			}
			if s.Dead[uint16(entity)] {
				return []Packet{{"tutorial_apc_death_ack", 1, 39, []byte{1}}}, nil
			}
			s.Dead[uint16(entity)] = true
			if s.RoomDead == nil {
				s.RoomDead = map[uint32]map[uint16]bool{}
			}
			s.RoomDead[s.Room.ID] = s.Dead
			body := binary.LittleEndian.AppendUint16(nil, uint16(entity))
			body = append(body, 0, 0, 0, 0, 255, 0, 0)
			packets := []Packet{{"tutorial_apc_death_ack", 1, 39, []byte{1}}, {"tutorial_apc_retired", 0, 38, body}}
			a := s.Room.AICharacters[entity-12288]
			if !a.Friendly && a.Rank == 3 && [2]byte{s.Room.X, s.Room.Y} == s.Dungeon.Boss {
				s.BossTarget = uint16(entity)
				more, e := s.completeBoss()
				if e != nil {
					return nil, e
				}
				packets = append(packets, more...)
			}
			return packets, nil
		}
		if entity < 4096 || int(entity-4096) >= len(s.Room.Monsters) {
			return nil, fmt.Errorf("death refers to unknown source scene entity")
		}
		if s.Dead == nil {
			s.Dead = map[uint16]bool{}
		}
		if s.Dead[uint16(entity)] {
			return []Packet{{"tutorial_death_ack", 1, 39, []byte{1}}}, nil
		}
		body := binary.LittleEndian.AppendUint16(nil, uint16(entity))
		body = append(body, 0, 0, 0, 0, 255, 0, 0)
		// Current CN adds the final u8 at 145710aac; the old DFO eight-byte
		// no-drop shape omits it. Entity + zero drop count precede four flags.
		// This first-playable tutorial path retires source scene entities.
		// Loot/experience and authoritative combat are separate pending rules.
		packets, err := s.DeathPackets(uint16(entity), b, body)
		if err == nil {
			s.Dead[uint16(entity)] = true
			if s.RoomDead == nil {
				s.RoomDead = map[uint32]map[uint16]bool{}
			}
			s.RoomDead[s.Room.ID] = s.Dead

			roomClearNotified := false
			if !s.Normal && s.OnClear != nil && len(s.Dead) == len(s.Room.Monsters) {
				if e := s.OnClear(s.Room.ID); e != nil {
					return nil, e
				}
				roomClearNotified = true
			}
			if s.Room.Monsters[entity-4096].Rank == 3 && [2]byte{s.Room.X, s.Room.Y} == s.Dungeon.Boss {
				s.BossTarget = uint16(entity)
			}
			if [2]byte{s.Room.X, s.Room.Y} == s.Dungeon.Boss {
				for _, row := range s.Room.BossFocusRows {
					if entity == 4096+row {
						s.BossTarget = uint16(entity)
					}
				}
			}
			if s.BossTarget != 0 {
				more, e := s.completeBoss()
				if e != nil {
					return nil, e
				}
				packets = append(packets, more...)
			}
			if !s.Completed && !s.Normal && [2]byte{s.Room.X, s.Room.Y} == s.Dungeon.Boss && len(s.Room.ScriptClearRows) > 0 {
				ready := true
				for _, row := range s.Room.ScriptClearRows {
					ready = ready && s.Dead[uint16(4096+row)]
				}
				if ready {
					if s.OnClear != nil && !roomClearNotified {
						if e := s.OnClear(s.Room.ID); e != nil {
							return nil, e
						}
					}
					s.Completed = true
					packets = append(packets, Packet{"source_script_final_complete", 0, 31, make([]byte, 4)})
				}
			}
		}
		return packets, err
	case 117:
		// CN captured boss check is 48 bytes, including opaque actor/check
		// fields. Its actor/target prefix is shared by the tutorial and story.
		if !s.Active || !s.Loaded || len(b) != 48 || binary.LittleEndian.Uint16(b) != s.Actor || [2]byte{s.Room.X, s.Room.Y} != s.Dungeon.Boss {
			return nil, fmt.Errorf("invalid boss check")
		}
		target := binary.LittleEndian.Uint16(b[2:])
		found := false
		hasRankedBoss := false
		for _, m := range s.Room.Monsters {
			hasRankedBoss = hasRankedBoss || m.Rank == 3
		}
		for _, a := range s.Room.AICharacters {
			if a.Rank == 3 {
				hasRankedBoss = true
			}
		}
		for _, m := range s.Room.Monsters {
			focus := len(s.Room.BossFocusRows) == 0
			for _, row := range s.Room.BossFocusRows {
				focus = focus || row == m.Row
			}
			if uint16(4096+m.Row) == target && (m.Rank == 3 || !hasRankedBoss && m.Team != 0 && focus) {
				found = true
			}
		}
		for _, a := range s.Room.AICharacters {
			if uint16(12288+a.Row) == target && a.Rank == 3 && !a.Friendly {
				found = true
			}
		}
		if !found || s.BossTarget != 0 && s.BossTarget != target {
			return nil, fmt.Errorf("boss target mismatch")
		}
		s.BossTarget = target
		s.BossCheckRequested = true
		if s.Completed {
			return []Packet{{"boss_check_replayed", 0, 115, binary.LittleEndian.AppendUint16([]byte{1, 1}, target)}}, nil
		}
		return s.completeBoss()
	case 43:
		return s.Pickup(b)
	case 46, 69, 70, 71, 72:
		return s.Settlement(id, b)
	case 47:
		return s.DiscardGold(b)
	case 393:
		return s.UnsealRandomOption(b)
	case 143:
		return s.TutorialFlag(b)
	case 44:
		return s.UseStackable(b)
	case 19:
		return s.MoveEquipment(b)
	case 45:
		if len(b) == 128 && b[0] == s.Room.X && b[1] == s.Room.Y {
			return s.changeLayer(b)
		}
		// Current CN airship transition capture is 128 decrypted bytes,
		// unlike the DFO reference's 160. Only the verified target XY is
		// projected here; retained actor/check/transition fields stay opaque.
		if !s.Active || !s.Loaded || len(b) != 128 {
			return nil, fmt.Errorf("unexpected tutorial room transition")
		}
		x, y := b[0], b[1]
		distance := func(a, b byte) int {
			n := int(a) - int(b)
			if n < 0 {
				return -n
			}
			return n
		}
		if distance(x, s.Room.X)+distance(y, s.Room.Y) != 1 {
			return nil, fmt.Errorf("non-adjacent tutorial transition")
		}
		for _, room := range s.Dungeon.Rooms {
			if room.X != x || room.Y != y {
				continue
			}
			var seed uint32
			if e := binary.Read(rand.Reader, binary.LittleEndian, &seed); e != nil {
				return nil, e
			}
			snapshot := room
			snapshot.Monsters = nil
			snapshot.AICharacters = nil
			for _, m := range room.Monsters {
				if !s.RoomDead[room.ID][uint16(4096+m.Row)] {
					snapshot.Monsters = append(snapshot.Monsters, m)
				}
			}
			for _, a := range room.AICharacters {
				if !s.RoomDead[room.ID][uint16(12288+a.Row)] {
					snapshot.AICharacters = append(snapshot.AICharacters, a)
				}
			}
			body, e := gamewire.StartMapState(snapshot, seed, 0, 1)
			if e != nil {
				return nil, e
			}
			fatigue, e := s.spendRoomFatigue(room)
			if e != nil {
				return nil, e
			}
			s.Room = room
			s.Loaded = false
			s.Dead = s.RoomDead[room.ID]
			packets := []Packet{{"tutorial_room_transition_ack", 1, 45, []byte{1}}}
			packets = append(packets, fatigue...)
			return append(packets, Packet{"tutorial_next_room", 0, 29, body}), nil
		}
		return nil, fmt.Errorf("room absent from source tutorial maze")
	}
	return nil, fmt.Errorf("tutorial command not implemented")
}

// Start 开始本副本并返回客户端进图所需的推送:疲劳(NOTI36,仅普通副本)、
// 副本信息(NOTI28)和起始地图(NOTI29)。CMD16 路径在其前面再加选图应答;
// “开始下个任务”路径(结果窗 CMD72 {1,1,1})没有 CMD16,由服务端直接推送这组
// 通知(当前客户端 146e64e60 对 action 1 只显示提示并等待,v70 实测之后不再发
// 任何选图请求)。
func (s *Session) Start() ([]Packet, error) {
	if !s.Gate || s.Active {
		return nil, fmt.Errorf("dungeon start requires an unstarted gated session")
	}
	var seed uint32
	if e := binary.Read(rand.Reader, binary.LittleEndian, &seed); e != nil {
		return nil, e
	}
	body, e := gamewire.StartMap(s.Room, seed)
	if e != nil {
		return nil, e
	}
	fatigue, e := s.spendRoomFatigue(s.Room)
	if e != nil {
		return nil, e
	}
	s.Active = true
	s.StartedAt = time.Now()
	return append(fatigue, Packet{"tutorial_dungeon_info", 0, 28, gamewire.DungeonInfo(s.Dungeon, uint64(seed))}, Packet{"tutorial_start_map", 0, 29, body}), nil
}

func (s *Session) spendRoomFatigue(room catalog.Room) ([]Packet, error) {
	if !s.Normal || s.Dungeon.NoFatigue || s.Dungeon.FatigueStartOnly && [2]byte{room.X, room.Y} != s.Dungeon.Start {
		return nil, nil
	}
	if s.Store == nil || s.Role == 0 || s.Run == "" || s.FatigueLimit == 0 {
		return nil, fmt.Errorf("normal dungeon fatigue owner missing")
	}
	used, limit, _, err := s.Store.SpendFatigue(context.Background(), s.Role, fmt.Sprintf("fatigue:%s:%d", s.Run, room.ID), 1)
	if err != nil {
		return nil, err
	}
	s.FatigueUsed, s.FatigueLimit = used, limit
	return []Packet{{"fatigue_updated", 0, 36, gamewire.FatigueState(used, limit)}}, nil
}

func (s *Session) completeBoss() ([]Packet, error) {
	if s.Completed || s.BossTarget == 0 || !s.Dead[s.BossTarget] {
		return nil, nil
	}
	// A cinematic dummy boss in an earlier layer is not the quest clear map.
	// Never open settlement until the PVF objective's actual map was entered.
	if s.Dungeon.ClearMap != 0 && s.Room.ID != s.Dungeon.ClearMap {
		return nil, nil
	}
	for _, m := range s.Room.Monsters {
		if m.Rank == 3 && !s.Dead[uint16(4096+m.Row)] {
			return nil, nil
		}
	}
	for _, a := range s.Room.AICharacters {
		if a.Rank == 3 && !a.Friendly && !s.Dead[uint16(12288+a.Row)] {
			return nil, nil
		}
	}
	for _, row := range s.Room.BossFocusRows {
		if !s.Dead[uint16(4096+row)] {
			return nil, nil
		}
	}
	if s.OnClear != nil {
		if e := s.OnClear(s.Room.ID); e != nil {
			return nil, e
		}
	}
	s.Completed = true
	var packets []Packet
	if s.BossCheckRequested {
		packets = append(packets, Packet{"quest_dungeon_boss_confirmed", 0, 115, binary.LittleEndian.AppendUint16([]byte{1, 1}, s.BossTarget)})
	}
	return append(packets, Packet{"quest_dungeon_clear_enabled", 0, 31, make([]byte, 4)}), nil
}
