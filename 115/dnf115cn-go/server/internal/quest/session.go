package quest

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"dnflocal/internal/pvf"
	"dnflocal/internal/world"
	"encoding/binary"
	"fmt"
	"sort"
	"strings"
)

type Packet struct {
	Name string
	Kind byte
	ID   uint16
	Body []byte
}
type Session struct {
	ExpertJobs *catalog.ExpertJobs
	Dirty      bool
	Dungeons   *catalog.Dungeons
	Catalog    *catalog.QuestCatalog
	Gameplay   *catalog.Gameplay
	Starter    *catalog.Starter
	Store      *characters.Store
	Role       characters.Role
	World      *world.Session
}

func cells(c []pvf.Token, tag string) []pvf.Token {
	for i, t := range c {
		if t.Type == 3 && strings.EqualFold(t.Text, tag) {
			j := i + 1
			for j < len(c) && c[j].Type != 3 {
				j++
			}
			return c[i+1 : j]
		}
	}
	return nil
}
func objective(d catalog.QuestDefinition) bool {
	return ObjectiveSupported(d)
}

// ObjectiveSupported is shared by runtime and the whole-chain audit so the
// report cannot drift into a separate hardcoded list of supported kinds.
func ObjectiveSupported(d catalog.QuestDefinition) bool {
	if len(d.Pending) > 0 {
		return false
	}
	c := d.ObjectiveCells
	switch d.Kind {
	case "[seek n meet npc]", "[seeking]":
		_, _, e := catalog.QuestDelivery(d)
		return e == nil
	case "[no conditions]":
		return len(c) == 0
	case "[clear map]", "[meet npc]":
		return len(c) == 1 && c[0].Type == 0 && c[0].Value > 0
	case "[register adventure collection equip item]":
		return len(c) == 1 && c[0].Type == 0 && c[0].Value > 0
	case "[reach the range]":
		if len(c) != 6 {
			return false
		}
		for _, v := range c {
			if v.Type != 0 || v.Value < 0 {
				return false
			}
		}
		return c[4].Value > 0 && c[5].Value > 0
	}
	return false
}

// supportedQuestGrade reports the grades this build can hand out. The current
// source declares odyssey-only guide quests through their own grade
// ("[arad odyssey]", for example n_quest 23116/23118/23119/23121), so that
// grade is admitted only for a character whose client mode is odyssey. Adding
// it to the unconditional list would expose odyssey content to ordinary
// characters as soon as they reach the level gate.
func supportedQuestGrade(grade string, mode byte) bool {
	grade = strings.ToLower(strings.TrimSpace(grade))
	switch grade {
	case "[arad odyssey]":
		return mode == characters.CharacterModeOdyssey
	case "", "[normal]", "[side]", "[sub]", "[epic]", "[episode]", "[realization]", "[guide]", "[adventure guide]", "[mission]", "[achievement]", "[daily]", "[normaly repeat]", "[special daily]", "[common unique]", "[system]", "[special]":
		return true
	default:
		return strings.HasPrefix(grade, "[daily") || strings.HasPrefix(grade, "[special daily")
	}
}
func (s *Session) reward(d catalog.QuestDefinition) (catalog.QuestReward, error) {
	r, e := catalog.QuestRewards(s.Gameplay.Rules["n_quest/questparameter.etc"], d, s.Role.Level, s.Role.Profession, s.Role.Growth, *s.Gameplay)
	if e != nil || r.Expert == nil {
		return r, e
	}
	if s.ExpertJobs == nil {
		return r, fmt.Errorf("expert profession catalog unavailable")
	}
	state, e := s.ExpertJobs.Initial(r.Expert.Type)
	if e != nil {
		return r, e
	}
	p, e := s.Starter.Profession(s.Role.Profession)
	if e != nil {
		return r, e
	}
	for _, sk := range state.Skills {
		if _, ok := p.SkillDefinitions[sk.ID]; !ok {
			return r, fmt.Errorf("expert skill definition missing for profession")
		}
	}
	r.Expert = &state
	return r, nil
}
func (s *Session) Available(qs []characters.QuestState) []uint32 {
	states := map[uint32]characters.QuestState{}
	for _, q := range qs {
		states[uint32(q.ID)] = q
	}
	p, e := s.Starter.Profession(s.Role.Profession)
	if e != nil {
		return nil
	}
	var out []uint32
	for id, d := range s.Catalog.Quests {
		if id == 0 || id >= 40000 || states[id].Status == "completed" {
			continue
		}
		if states[id].Status == "accepted" {
			out = append(out, id)
			continue
		}
		// Expert-job entry quests are exposed by the source NPC through
		// `[npc index]`, not `[exposed by npc]`; the latter is absent in the
		// current PVF files.  Do not reject them merely because the optional
		// projection is omitted.  Other quests still require a positive
		// exposed-by-NPC projection when one is present.
		visibleByNPC := d.ExposedByNPC != 0
		if strings.HasPrefix(strings.ToLower(d.Script.Path), "n_quest/expertjob/") {
			visibleByNPC = true
		}
		if len(d.Pending) > 0 || !supportedQuestGrade(d.Grade, s.Role.Mode) || !visibleByNPC || d.IsEvent || d.HasCreatureRequirement || d.HasExpertRequirement || uint32(s.Role.Level) < d.MinimumLevel || uint32(s.Role.Level) > d.MaximumLevel {
			continue
		}
		allowed := len(d.Jobs) == 0
		for _, j := range d.Jobs {
			if j == "[all]" || j == p.Job {
				allowed = true
			}
		}
		if len(d.PrerequisiteGroups) > 0 {
			allowedGroup := false
			for _, group := range d.PrerequisiteGroups {
				complete := true
				for _, prerequisite := range group {
					if states[prerequisite].Status != "completed" {
						complete = false
						break
					}
				}
				if complete {
					allowedGroup = true
					break
				}
			}
			allowed = allowed && allowedGroup
		}
		for _, collision := range d.CollisionQuests {
			if states[collision].Status == "completed" {
				allowed = false
			}
		}
		for _, grow := range d.GrowTypes {
			if grow != -1 && d.JobChangeQuest != 1 && d.JobChangeQuest != 10 && d.JobChangeQuest != 20 && grow != int32(s.Role.Growth)+1 {
				allowed = false
			}
		}
		if allowed {
			out = append(out, id)
		}
	}
	sort.Slice(out, func(i, j int) bool { return out[i] < out[j] })
	return out
}
func (s *Session) Refresh() ([]Packet, error) {
	total, e := s.Store.TotalExperience(context.Background(), s.Role.ID)
	if e != nil {
		return nil, e
	}
	s.Role.Level = s.Gameplay.Level(total)
	if s.World != nil {
		s.World.Role.Level = s.Role.Level
	}
	qs, e := s.Store.Quests(context.Background(), s.Role.ID, s.Catalog.Source.Checksum)
	if e != nil {
		return nil, e
	}
	s.Dirty = false
	return []Packet{{"quest_triggers_restored", 0, 291, gamewire.QuestTriggers(qs)}, {"quests_completed_restored", 0, 342, gamewire.CompletedQuests(qs)}, {"quests_available", 0, 21, gamewire.AvailableQuests(s.Role.Level, s.Available(qs))}}, nil
}
func (s *Session) HasNPC(id uint32) bool {
	if s.World == nil {
		return false
	}
	p := s.World.Position
	a := s.World.Catalog.Areas[catalog.AreaKey(p.Town, p.Area)]
	scripts := append([]catalog.Script{a.Map}, a.ImportedScripts...)
	for _, script := range scripts {
		c := cells(script.Cells, "[NPC]")
		for i := 0; i+4 < len(c); i += 5 {
			if c[i].Type == 0 && uint32(c[i].Value) == id && c[i+1].Type == 6 {
				return true
			}
		}
	}
	return false
}
func (s *Session) SettlePosition() error {
	qs, e := s.Store.Quests(context.Background(), s.Role.ID, s.Catalog.Source.Checksum)
	if e != nil {
		return e
	}
	if s.World == nil {
		return nil
	}
	p := s.World.Position
	for _, q := range qs {
		if q.Status != "accepted" || q.Remaining == 0 {
			continue
		}
		d := s.Catalog.Quests[uint32(q.ID)]
		c := d.ObjectiveCells
		ready := false
		if d.Kind == "[no conditions]" && objective(d) {
			ready = true
		}
		if d.Kind == "[meet npc]" && objective(d) {
			ready = s.HasNPC(uint32(c[0].Value))
		}
		if (d.Kind == "[seek n meet npc]" || d.Kind == "[seeking]") && objective(d) {
			_, check := s.deliveryReady(d)
			ready = check == nil
		}
		if d.Kind == "[reach the range]" && objective(d) && p.Town == uint32(c[0].Value) && p.Area == uint32(c[1].Value) {
			ready = world.Contains([4]int32{c[2].Value, c[3].Value, c[4].Value, c[5].Value}, p.X, p.Y)
		}
		if d.Kind == "[register adventure collection equip item]" && objective(d) {
			// 图鉴条件在服务端已经具备(存档里有登记记录)就补记进度:重登后
			// 客户端的任务面板同样要靠 remaining=0 才判定条件满足。
			registered, regErr := s.Store.AdventureRegistered(context.Background(), s.Role.ID, s.Catalog.Source.Checksum)
			if regErr != nil {
				return regErr
			}
			ready = registered[uint32(c[0].Value)]
		}
		if ready {
			s.Dirty = true
			if e = s.Store.ProgressQuest(context.Background(), s.Role.ID, q.ID, s.Catalog.Source.Checksum); e != nil {
				return e
			}
		}
	}
	return nil
}

// SettleAdventureCollection 把"登记装备"类任务里条件其实已经满足的进度补记上
// (remaining=0),让客户端任务面板判定条件已完成。
//
// 为什么必须由服务端推进:客户端无法在本地判定 "[register adventure collection
// equip item]" 这类图鉴条件,它显示的是服务端下发的进度(QuestTriggers/NOTI291 里的
// remaining)。如果只在收到 CMD33 时才校验,就会形成死锁——条件没显示满足,客户端
// 不给交任务;不交任务,服务端永远不校验。条件在服务端已经具备(存档里有该模板的
// 登记记录)时就该把进度记上,与 "[reach the range]" 在 SettlePosition 里的自动
// 记账同一条思路。
//
// 三个调用点都必须覆盖,缺一个都会漏:登录首次下发任务状态之前、接任务之后
// (重接会把 remaining 复位成 1)、以及城镇位置结算时。
func (s *Session) SettleAdventureCollection() (bool, error) {
	qs, e := s.Store.Quests(context.Background(), s.Role.ID, s.Catalog.Source.Checksum)
	if e != nil {
		return false, e
	}
	changed := false
	registered := map[uint32]bool{}
	loaded := false
	for _, q := range qs {
		if q.Status != "accepted" || q.Remaining == 0 {
			continue
		}
		d, ok := s.Catalog.Quests[uint32(q.ID)]
		if !ok || d.Kind != "[register adventure collection equip item]" || !objective(d) {
			continue
		}
		if !loaded {
			registered, e = s.Store.AdventureRegistered(context.Background(), s.Role.ID, s.Catalog.Source.Checksum)
			if e != nil {
				return false, e
			}
			loaded = true
		}
		if !registered[uint32(d.ObjectiveCells[0].Value)] {
			continue
		}
		if e = s.Store.ProgressQuest(context.Background(), s.Role.ID, q.ID, s.Catalog.Source.Checksum); e != nil {
			return false, e
		}
		s.Dirty = true
		changed = true
	}
	return changed, nil
}

func (s *Session) ClearMap(id uint32) error {
	qs, e := s.Store.Quests(context.Background(), s.Role.ID, s.Catalog.Source.Checksum)
	if e != nil {
		return e
	}
	for _, q := range qs {
		d := s.Catalog.Quests[uint32(q.ID)]
		if q.Status == "accepted" && d.Kind == "[clear map]" && objective(d) && uint32(d.ObjectiveCells[0].Value) == id {
			s.Dirty = true
			if e = s.Store.ProgressQuest(context.Background(), s.Role.ID, q.ID, s.Catalog.Source.Checksum); e != nil {
				return e
			}
		}
	}
	return nil
}
func (s *Session) Handle(id uint16, p []byte) ([]Packet, error) {
	q, e := gamewire.QuestID(id, p)
	if e != nil {
		return nil, e
	}
	d, ok := s.Catalog.Quests[uint32(q)]
	if !ok {
		return nil, fmt.Errorf("quest absent from current PVF")
	}
	ctx := context.Background()
	src := s.Catalog.Source.Checksum
	var out []Packet
	switch id {
	case 31:
		qs, e := s.Store.Quests(ctx, s.Role.ID, src)
		if e != nil {
			return nil, e
		}
		// Old server quest accept SQL 191102 gates the insert on character
		// facts: level>=2, tutorial_completed=1, not already finished, and
		// fewer than 30 character_quest rows (re-inserting the same quest is
		// explicitly exempt from the cap). Reproduce the same admission
		// checks before the PVF eligibility path.
		if s.Role.Level < 2 {
			return nil, fmt.Errorf("quest accept refused: character level below 2")
		}
		tutorialDone, e := s.Store.TutorialCompleted(ctx, s.Role.ID, src)
		if e != nil {
			return nil, e
		}
		if !tutorialDone {
			return nil, fmt.Errorf("quest accept refused: tutorial not completed")
		}
		active, sameQuest := 0, false
		for _, v := range qs {
			if v.Status == "accepted" {
				active++
				if v.ID == q {
					sameQuest = true
				}
			}
		}
		if !sameQuest && active >= 30 {
			return nil, fmt.Errorf("quest accept refused: quest slots full (30)")
		}
		eligible := false
		for _, i := range s.Available(qs) {
			if i == uint32(q) {
				eligible = true
			}
		}
		if !eligible {
			return nil, fmt.Errorf("quest prerequisites, level or reward not satisfied")
		}
		if !objective(d) {
			return nil, fmt.Errorf("quest objective is visible from PVF but its state owner is not implemented")
		}
		reward, rewardErr := s.reward(d)
		if e = rewardErr; e != nil {
			return nil, fmt.Errorf("quest reward is visible from PVF but cannot be committed: %w", e)
		}
		if reward.Expert != nil {
			state, err := s.Store.ExpertJob(ctx, s.Role.ID)
			if err != nil {
				return nil, err
			}
			if state.Type != 0 {
				return nil, fmt.Errorf("character already has an expert profession")
			}
		}
		for _, v := range qs {
			if v.ID == q && v.Status == "accepted" {
				return []Packet{{"quest_accept_retry", 1, 31, gamewire.QuestAccepted(q, v.Remaining)}}, nil
			}
		}
		remaining := uint32(1)
		if d.Kind == "[no conditions]" {
			remaining = 0
		}
		if d.Kind == "[meet npc]" && s.HasNPC(uint32(d.ObjectiveCells[0].Value)) {
			remaining = 0
		}
		if d.Kind == "[seek n meet npc]" || d.Kind == "[seeking]" {
			if _, check := s.deliveryReady(d); check == nil {
				remaining = 0
			}
		}
		if e = s.Store.AcceptQuest(ctx, s.Role.ID, q, src, remaining); e != nil {
			return nil, e
		}
		out = append(out, Packet{"quest_accepted", 1, 31, gamewire.QuestAccepted(q, remaining)})
		// 重接任务会把 remaining 复位成 1;如果图鉴条件其实早就满足(存档里有登记
		// 记录),这里立刻补记,避免玩家再走一遍"条件不显示完成"的死锁。
		if _, e = s.SettleAdventureCollection(); e != nil {
			return nil, e
		}
	case 32:
		if e = s.Store.AbandonQuest(ctx, s.Role.ID, q, src); e != nil {
			return nil, e
		}
		out = append(out, Packet{"quest_abandoned", 1, 32, binary.LittleEndian.AppendUint16([]byte{1}, q)})
	case 33:
		if !objective(d) {
			return nil, fmt.Errorf("quest progress objective unsupported")
		}
		switch d.Kind {
		case "[seek n meet npc]", "[seeking]":
			if _, e = s.deliveryReady(d); e != nil {
				return nil, e
			}
		case "[meet npc]":
			if !s.HasNPC(uint32(d.ObjectiveCells[0].Value)) {
				return nil, fmt.Errorf("quest NPC not in current source area")
			}
		case "[clear map]":
			// 当前客户端在副本结算(CMD46 之后)立刻对 `[clear map]` 任务发 CMD33
			// (2026-09-16 v68 实测 21004a0c… / 21004b0c…)。通关本身由副本会话
			// OnClear→ClearMap 在服务端记账;这里只在该记账已把 remaining 置 0 时
			// 确认,避免对合法通关回失败码 19。未通关的地图仍拒绝。
			qs, e := s.Store.Quests(ctx, s.Role.ID, src)
			if e != nil {
				return nil, e
			}
			cleared := false
			for _, v := range qs {
				if v.ID == q && v.Status == "accepted" && v.Remaining == 0 {
					cleared = true
				}
			}
			if !cleared {
				return nil, fmt.Errorf("quest map clear not recorded by the dungeon owner")
			}
		case "[register adventure collection equip item]":
			// 该类型的 `[int data]` 是必须登记进冒险图鉴的那件装备模板号
			// (21651 → 100261068,即前置任务 21650 发的鞋子)。客户端在图鉴登记
			// 成功后才会对本任务发 CMD33;服务端只认存档里真实发生过的登记
			// (CMD2139 按请求格位读出的模板号),不按任务自身的 ID 直接放行。
			registered, e := s.Store.AdventureRegistered(ctx, s.Role.ID, src)
			if e != nil {
				return nil, e
			}
			if !registered[uint32(d.ObjectiveCells[0].Value)] {
				return nil, fmt.Errorf("quest adventure collection item is not registered yet")
			}
		case "[reach the range]":
			if s.World == nil || len(d.ObjectiveCells) != 6 {
				return nil, fmt.Errorf("quest range owner unavailable")
			}
			position := s.World.Position
			cells := d.ObjectiveCells
			if position.Town != uint32(cells[0].Value) || position.Area != uint32(cells[1].Value) ||
				!world.Contains([4]int32{cells[2].Value, cells[3].Value, cells[4].Value, cells[5].Value}, position.X, position.Y) {
				return nil, fmt.Errorf("quest range not reached")
			}
		default:
			return nil, fmt.Errorf("quest progress operation does not match source objective")
		}
		if e = s.Store.ProgressQuest(ctx, s.Role.ID, q, src); e != nil {
			return nil, e
		}
		// CMD33 success handler1456e6d1b/d24 consumes quest16,remaining32
		// and invokes1453a22a0 (QUEST_COMPLETE1). NOTI291 alone restores data
		// but does not release the pending progress action/dialog.
		out = append(out, Packet{"quest_progress_confirmed", 1, 33, binary.LittleEndian.AppendUint32(binary.LittleEndian.AppendUint16([]byte{1}, q), 0)})
	case 34:
		if binary.LittleEndian.Uint16(p[4:]) != 65535 {
			return nil, fmt.Errorf("choice reward not implemented")
		}
		if !objective(d) {
			return nil, fmt.Errorf("unsupported objective")
		}
		var materials []catalog.QuestMaterial
		if d.Kind == "[seek n meet npc]" || d.Kind == "[seeking]" {
			// Completed receipts may replay after materials have been consumed.
			states, err := s.Store.Quests(ctx, s.Role.ID, src)
			if err != nil {
				return nil, err
			}
			completed := false
			for _, state := range states {
				completed = completed || state.ID == q && state.Status == "completed"
			}
			if !completed {
				materials, e = s.deliveryReady(d)
				if e != nil {
					return nil, e
				}
				if e = s.Store.ProgressQuest(ctx, s.Role.ID, q, src); e != nil {
					return nil, e
				}
			}
		}
		if d.Kind == "[no conditions]" {
			if e = s.Store.ProgressQuest(ctx, s.Role.ID, q, src); e != nil {
				return nil, e
			}
		}
		if d.Kind == "[meet npc]" && s.HasNPC(uint32(d.ObjectiveCells[0].Value)) {
			if e = s.Store.ProgressQuest(ctx, s.Role.ID, q, src); e != nil {
				return nil, e
			}
		}
		if e = s.SettlePosition(); e != nil {
			return nil, e
		}
		reward, e := s.reward(d)
		if e != nil {
			return nil, e
		}
		receipt, e := s.Store.FinishQuest(ctx, s.Role.ID, q, src, reward, s.Gameplay.Level, materials...)
		if e != nil {
			return nil, e
		}
		currentXP, e := s.Store.TotalExperience(ctx, s.Role.ID)
		if e != nil {
			return nil, e
		}
		s.Role.Level = s.Gameplay.Level(currentXP)
		if s.World != nil {
			s.World.Role.Level = s.Role.Level
		}
		// Replayed completion still receives the same frozen reward shape; the
		// receipt prevents a second asset grant while allowing client recovery.
		if receipt.Expert != nil {
			state, err := s.Store.ExpertJob(ctx, s.Role.ID)
			if err != nil {
				return nil, err
			}
			basic, err := gamewire.UserInfoBasic(uint16(s.Role.ID), s.Role.Name, s.Role.Profession, s.Role.Growth, s.Role.Level, s.Role.Mode)
			if err != nil {
				return nil, err
			}
			worn, err := s.Store.Items(ctx, s.Role.ID)
			if err != nil {
				return nil, err
			}
			basic, err = gamewire.BasicWithEquipment(basic, s.Role.Name, worn)
			if err != nil {
				return nil, err
			}
			basic, err = gamewire.WithExpertJob(basic, state)
			if err != nil {
				return nil, err
			}
			info, err := gamewire.ExpertJobInfo(state)
			if err != nil {
				return nil, err
			}
			out = append(out, Packet{"expert_profession_changed", 0, 2, basic}, Packet{"expert_profession_initialized", 0, 205, info})
		}
		out = append(out, Packet{"quest_reward_committed", 1, 34, gamewire.QuestFinished(q, receipt.Experience, receipt.Items...)})
		items, e := s.Store.Items(ctx, s.Role.ID)
		if e != nil {
			return nil, e
		}
		gold, e := s.Store.Gold(ctx, s.Role.ID)
		if e != nil {
			return nil, e
		}
		rows := []gamewire.ItemRecord{gamewire.GoldRecord(gold)}
		for _, i := range items {
			if i.Space == 0 {
				rows = append(rows, gamewire.StoredItemRecord(i))
			}
		}
		total, e := s.Store.TotalExperience(ctx, s.Role.ID)
		if e != nil {
			return nil, e
		}
		points, e := s.Store.RemainingSkillPoints(ctx, s.Role.ID, s.Gameplay.Level(total), *s.Gameplay)
		if e != nil {
			return nil, e
		}
		out = append(out, Packet{"quest_inventory_reward", 0, 13, gamewire.ItemList(0, rows, true)}, Packet{"quest_experience_reward", 0, 37, gamewire.ExperiencePoints(s.Gameplay.Level(total), total, points)})
	default:
		return nil, fmt.Errorf("unknown quest operation")
	}
	refresh, e := s.Refresh()
	return append(out, refresh...), e
}
