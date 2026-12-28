package main

import (
	"context"
	"crypto/sha256"
	"dfolauncher/gm/internal/dbx"
	"dfolauncher/gm/internal/servercompat/catalog"
	"dfolauncher/gm/internal/servercompat/catalog/pvf"
	"dfolauncher/gm/internal/servercompat/character"
	"dfolauncher/gm/internal/servercompat/inventory"
	"dfolauncher/gm/internal/servercompat/quest"
	"dfolauncher/gm/internal/servercompat/storage"
	"encoding/json"
	"errors"
	"fmt"
	"sort"
	"strings"
)

type manageRequest struct {
	Name           string   `json:"name"`
	ID             string   `json:"id"`
	Account        int64    `json:"account"`
	Character      int64    `json:"character"`
	Action         string   `json:"action"`
	Template       uint32   `json:"template"`
	Amount         uint32   `json:"amount"`
	ExpectedAmount *uint32  `json:"expected_amount,omitempty"`
	Quests         []uint16 `json:"quests"`
	Reason         string   `json:"reason"`
	Level          byte     `json:"level,omitempty"`
	Plan           string   `json:"plan,omitempty"`
	Revision       string   `json:"revision,omitempty"`
	Collection     string   `json:"collection,omitempty"`
	Space          byte     `json:"space,omitempty"`
	Slot           uint16   `json:"slot,omitempty"`
	Group          byte     `json:"group,omitempty"`
}

// questStateRead 是「读某个角色的任务状态」那一条语句（GM 的任务页与任务组操作共用）。
//
// PostgreSQL 侧带 FOR UPDATE（事务内独占这一批行）；SQLite 侧没有行锁，写事务本身由
// DSN 的 _txlock=immediate 串行化，所以去掉这个词、谓词与投影一字不改。
func questStateRead() dbx.SQL {
	return dbx.PGOnly("读取角色任务状态").Lite(`SELECT quest_id,status,progress,config_version,progress_model FROM character_quests WHERE character_id=?1 ORDER BY quest_id`)
}

// mainlineSkipSQL 是「一键完成主线任务」真正落库的那一条语句（单独抽出来是为了能测）。
//
// 为什么必须把「SELECT 的 WHERE」和「ON CONFLICT」一起看：SQLite 的 `INSERT ... SELECT ...`
// 后面直接跟 `ON CONFLICT` 时，语法分析器会把那个 ON 读成连表的 `JOIN ... ON`，语句在 DO
// 处报 `near "DO": syntax error`（实测 modernc.org/sqlite v1.59.0）；给 SELECT 补一个 WHERE
// 之后 ON 只可能是 upsert 子句。SQLite 档下「一键完成主线任务」整条不可用，死的就是这里。
//
// SQLite 没有数组类型：id 集合按 JSON 数组文本传进去，用 json_each 展开（服务端
// sql/sqlite/queries 的口径）。时间列是整数微秒。
func mainlineSkipSQL() dbx.SQL {
	return dbx.PGOnly("一键跳过主线任务").Lite(`INSERT INTO character_quests(character_id,quest_id,status,progress,config_version,progress_model,completed_at)
SELECT ?1,value,'completed',0,?3,'gm-mainline-skip-v1',(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER))
FROM json_each(CAST(?2 AS TEXT)) WHERE 1
ON CONFLICT(character_id,quest_id) DO UPDATE SET status='completed',progress=0,
completed_at=(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER))
WHERE character_quests.config_version=EXCLUDED.config_version AND character_quests.status='accepted'`)
}

func (s *server) manage(ctx context.Context, raw json.RawMessage) (any, error) {
	var req manageRequest
	if json.Unmarshal(raw, &req) != nil || req.Account <= 0 || req.Character <= 0 || len(req.ID) < 16 || len(req.ID) > 100 || !strings.HasPrefix(req.ID, "launcher-") || strings.TrimSpace(req.Reason) == "" {
		return nil, fmt.Errorf("管理请求参数无效")
	}
	switch req.Action {
	case "materials.set", "quests.ready", "quests.complete", "quests.abandon", "quests.mainline", "quests.prerequisites", "characters.archive", "inventory.amount", "inventory.delete":
	default:
		return nil, fmt.Errorf("不支持的管理操作")
	}
	if strings.HasPrefix(req.Action, "quests.") && req.Action != "quests.mainline" && (len(req.Quests) == 0 || len(req.Quests) > 100) {
		return nil, fmt.Errorf("单次请选择 1 至 100 个任务")
	}
	bagEdit := req.Action == "inventory.amount" || req.Action == "inventory.delete"
	if bagEdit && (req.Template == 0 || len(req.Revision) != 64 || req.ExpectedAmount == nil || *req.ExpectedAmount == 0) {
		return nil, fmt.Errorf("背包操作缺少原物品快照，请刷新后重试")
	}
	// 背包操作在审计事务内取得严格互斥锁；其他管理操作保持现有行为。
	if !bagEdit {
		release, err := s.store.HoldAdminGuard(ctx, true)
		if err != nil {
			return nil, err
		}
		defer release()
	}
	reason, _ := json.Marshal(req)
	g := storage.Grant{ID: req.ID, AccountID: req.Account, Character: req.Character, Reason: string(reason), Operator: s.operator}
	var previous []byte
	err := s.store.DB.QueryRow(ctx, dbx.Portable(`SELECT request FROM admin_grants WHERE grant_id=$1`).
		Op("读回发放请求"), req.ID).Scan(&previous)
	if err != nil && !errors.Is(err, dbx.ErrNoRows) {
		return nil, err
	}
	if err == nil {
		var old storage.Grant
		if json.Unmarshal(previous, &old) != nil || old.AccountID != g.AccountID || old.Character != g.Character || old.Reason != g.Reason {
			return nil, fmt.Errorf("流水号已用于不同操作")
		}
	}
	result, err := s.store.ApplyManagedGrant(ctx, g, func(tx dbx.Tx, role storage.Character) (json.RawMessage, json.RawMessage, error) {
		if bagEdit {
			// 背包编辑不再需要「事务内咨询锁」这一层：SQLite 的写事务本身就是独占的
			// （DSN _txlock=immediate 让所有写者串行化），与游戏会话的互斥由库文件旁边的
			// 管理租约负责（见 bridge_inventory.go 的背包编辑状态）。
			return s.editGMInventory(role.State, req)
		}
		var receipt any
		if req.Action == "characters.archive" {
			if req.Name == "" || req.Name != role.Name {
				return nil, nil, fmt.Errorf("请输入完整角色名确认删除")
			}
			if _, err := tx.Exec(ctx, dbx.PGOnly("归档（软删除）角色").Lite(`UPDATE characters SET deleted_at=(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER)) WHERE id=?1 AND account_id=?2`), role.ID, role.AccountID); err != nil {
				return nil, nil, err
			}
			receipt = map[string]any{"action": req.Action, "name": role.Name, "before": role.State, "archived": true}
		} else if req.Action == "materials.set" {
			slot, ok := inventory.AccountMaterialSlot(req.Template)
			if !ok {
				return nil, nil, fmt.Errorf("该物品不属于账号晶体仓库")
			}
			if _, err := tx.Exec(ctx, dbx.Portable(`INSERT INTO account_material_storage(account_id) VALUES($1) ON CONFLICT DO NOTHING`).
				Op("确保账号材料行存在"), req.Account); err != nil {
				return nil, nil, err
			}
			var before json.RawMessage
			if err := tx.QueryRow(ctx, dbx.PGOnly("独占读账号材料").Lite(`SELECT counts FROM account_material_storage WHERE account_id=?1`), req.Account).Scan(&before); err != nil {
				return nil, nil, err
			}
			material, err := inventory.ReadAccountMaterials(before)
			if err != nil {
				return nil, nil, err
			}
			if req.ExpectedAmount != nil && material.Counts[slot] != *req.ExpectedAmount {
				return nil, nil, fmt.Errorf("材料数量已从 %d 变为 %d，请刷新后再修改", *req.ExpectedAmount, material.Counts[slot])
			}
			if material.Counts == nil {
				material.Counts = map[uint16]uint32{}
			}
			if req.Amount == 0 {
				delete(material.Counts, slot)
			} else {
				material.Counts[slot] = req.Amount
			}
			after, err := material.Save()
			if err != nil {
				return nil, nil, err
			}
			if _, err = tx.Exec(ctx, dbx.PGOnly("写回账号材料").Lite(`UPDATE account_material_storage SET counts=?2,updated_at=(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER)) WHERE account_id=?1`), req.Account, after); err != nil {
				return nil, nil, err
			}
			receipt = map[string]any{"action": req.Action, "before": before, "after": after}
		} else if req.Action == "quests.mainline" || req.Action == "quests.prerequisites" {
			rows, err := tx.Query(ctx, questStateRead(), role.ID)
			if err != nil {
				return nil, nil, err
			}
			states, err := dbx.CollectRows(rows, func(row dbx.Row) (storage.QuestState, error) {
				var q storage.QuestState
				err := row.Scan(&q.ID, &q.Status, &q.Progress, &q.ConfigVersion, &q.ProgressModel)
				return q, err
			})
			if err != nil {
				return nil, nil, err
			}
			var plan mainlinePreview
			if req.Action == "quests.prerequisites" {
				if len(req.Quests) != 1 {
					return nil, nil, fmt.Errorf("追溯前置需要选择一个任务")
				}
				plan, err = s.questPrerequisitePlan(role, states, req.Quests[0])
			} else {
				plan, err = s.mainlinePlan(role, states, req.Level)
			}
			if err != nil {
				return nil, nil, err
			}
			if req.Plan == "" || req.Plan != plan.Signature {
				return nil, nil, fmt.Errorf("角色或任务已变化，请重新预览任务范围")
			}
			if len(plan.Quests) == 0 {
				return nil, nil, fmt.Errorf("没有符合条件的未完成任务")
			}
			ids := make([]int32, len(plan.Quests))
			for i, id := range plan.Quests {
				ids[i] = int32(id)
			}
			var tag dbx.Result
			idsJSON, e := json.Marshal(ids)
			if e != nil {
				return nil, nil, e
			}
			tag, err = tx.Exec(ctx, mainlineSkipSQL(), role.ID, string(idsJSON), role.ConfigVersion)
			if err != nil {
				return nil, nil, err
			}
			if tag.RowsAffected() != int64(len(ids)) {
				return nil, nil, fmt.Errorf("任务状态发生变化，整组操作已撤销")
			}
			receipt = map[string]any{"action": req.Action, "plan": plan, "rewards": false}
		} else {
			if req.Revision != "" {
				rows, err := tx.Query(ctx, questStateRead(), role.ID)
				if err != nil {
					return nil, nil, err
				}
				states, err := dbx.CollectRows(rows, func(row dbx.Row) (storage.QuestState, error) {
					var q storage.QuestState
					err := row.Scan(&q.ID, &q.Status, &q.Progress, &q.ConfigVersion, &q.ProgressModel)
					return q, err
				})
				if err != nil {
					return nil, nil, err
				}
				if gmQuestRevision(role, states) != req.Revision {
					return nil, nil, fmt.Errorf("角色或任务已变化，请刷新任务后再操作")
				}
			}
			data, err := gmQuestCatalog(s.paths)
			if err != nil {
				return nil, nil, err
			}
			if data.Source.SaveIdentity() != role.ConfigVersion {
				return nil, nil, fmt.Errorf("任务目录与角色版本不匹配")
			}
			before := []storage.QuestState{}
			seen := map[uint16]bool{}
			for _, id := range req.Quests {
				if seen[id] {
					continue
				}
				seen[id] = true
				definition, ok := data.Quests[uint32(id)]
				if !ok {
					return nil, nil, fmt.Errorf("任务 %d 不在当前目录", id)
				}
				var q storage.QuestState
				if err := tx.QueryRow(ctx, dbx.PGOnly("独占读单个任务状态").Lite(`SELECT quest_id,status,progress,config_version,progress_model FROM character_quests WHERE character_id=?1 AND quest_id=?2`), role.ID, id).Scan(&q.ID, &q.Status, &q.Progress, &q.ConfigVersion, &q.ProgressModel); err != nil {
					return nil, nil, fmt.Errorf("任务 %d 尚未接取", id)
				}
				if q.Status != "accepted" || q.ConfigVersion != data.Source.SaveIdentity() {
					return nil, nil, fmt.Errorf("任务 %d 不处于可修改的进行中状态", id)
				}
				before = append(before, q)
				if req.Action == "quests.abandon" {
					_, err = tx.Exec(ctx, dbx.Portable(`DELETE FROM character_quests WHERE character_id=$1 AND quest_id=$2`).
						Op("放弃任务"), role.ID, id)
				} else {
					_, model, e := quest.InitialProgress(definition)
					if e != nil || q.ProgressModel != model {
						return nil, nil, fmt.Errorf("任务 %d 的进度模型尚未闭环，拒绝强制修改", id)
					}
					if req.Action == "quests.ready" {
						_, err = tx.Exec(ctx, dbx.Portable(`UPDATE character_quests SET progress=0 WHERE character_id=$1 AND quest_id=$2`).
							Op("任务重置为可完成"), role.ID, id)
					} else {
						_, err = tx.Exec(ctx, dbx.PGOnly("任务标记完成").Lite(`UPDATE character_quests SET status='completed',progress=0,completed_at=(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER)) WHERE character_id=?1 AND quest_id=?2`), role.ID, id)
					}
				}
				if err != nil {
					return nil, nil, err
				}
			}
			receipt = map[string]any{"action": req.Action, "before": before, "quests": req.Quests, "rewards": false}
		}
		recorded, err := json.Marshal(receipt)
		return role.State, recorded, err
	})
	if err != nil {
		return nil, err
	}
	message := "修改已保存并记录审计"
	if req.Action == "inventory.amount" {
		message = "物品数量已保存，原期限与属性已保留"
	}
	if req.Action == "inventory.delete" {
		message = "物品已删除，删除前记录已保存到操作审计"
	}
	if req.Action == "materials.set" {
		message = "仓库数量已保存；同账号共享，重新进入角色后同步游戏显示"
	}
	if req.Action == "quests.mainline" {
		message = "主线任务已按预览完成，未发放奖励；重新选择角色后生效"
	}
	if req.Action == "quests.prerequisites" {
		message = "前置任务已按预览完成，未发放奖励，目标任务保留；重新选择角色后生效"
	}
	return map[string]any{"ok": true, "applied": result.Applied, "grant_id": req.ID, "message": message}, nil
}

type mainlinePreview struct {
	Quests    []uint16             `json:"quests"`
	Blocked   []uint16             `json:"blocked"`
	Before    []storage.QuestState `json:"before"`
	Level     byte                 `json:"level"`
	Signature string               `json:"signature"`
	// AnswerPicks 记录"哪个问答任务选了哪个答案索引"：答案分支被挡掉是玩家可见的
	// 行为变化（少完成几条任务），必须能在预览里解释清楚，而不是只体现在 Quests 变短。
	AnswerPicks map[uint16]uint16 `json:"answer_picks,omitempty"`
}

func gmQuestCells(tokens []pvf.Token, tag string) []pvf.Token {
	var out []pvf.Token
	inside := false
	for _, token := range tokens {
		if token.Type == 3 {
			inside = token.Text == tag
			continue
		}
		if inside {
			out = append(out, token)
		}
	}
	return out
}

// 与服务端目标角色规则一致：每组三项为职业、转职、觉醒，多组任选其一。
// 缺省条件不限制角色；存在但无法解析的条件禁止自动补完。
func gmQuestTargetAllowed(tokens []pvf.Token, job string, state character.State) (allowed, usable bool) {
	present := false
	for _, token := range tokens {
		if token.Type == 3 && token.Text == "[target character]" {
			present = true
			break
		}
	}
	if !present {
		return true, true
	}
	cells := gmQuestCells(tokens, "[target character]")
	if len(cells) == 0 || len(cells)%3 != 0 {
		return false, false
	}
	for i := 0; i < len(cells); i += 3 {
		j, advancement, awakening := cells[i], cells[i+1], cells[i+2]
		if j.Type != 6 || j.Text == "" || advancement.Type != 0 || awakening.Type != 0 ||
			advancement.Value < -1 || advancement.Value > 15 || awakening.Value < -1 || awakening.Value > 3 {
			return false, false
		}
		if (j.Text == "[all]" || j.Text == job) &&
			(advancement.Value == -1 || advancement.Value == int32(state.Advancement)) &&
			(awakening.Value == -1 || awakening.Value == int32(state.Awakening)) {
			allowed = true
		}
	}
	return allowed, true
}

// collisionsBlocked 判断一条任务是否被它的互斥同伴挡住：taken 里只要有一个
// [collision quest] 同伴是已占用状态，本任务就不可选。
//
// 口径与服务端 available.go 的 collisionsBlocked 一致（同伴 accepted 或 completed
// 都算占用）；GM 侧把"库里已占用"与"本次计划已勾选"合并成同一个 taken 集合。
func collisionsBlocked(collisions []uint32, taken map[uint32]bool) bool {
	for _, c := range collisions {
		if taken[c] {
			return true
		}
	}
	return false
}

// dedupeUint16 去重并保持升序不变（调用方已经排过序）。Blocked 的两个来源
// （资格筛选、结果兜底）在极端目录下会同时命中同一条任务。
func dedupeUint16(in []uint16) []uint16 {
	if len(in) < 2 {
		return in
	}
	out := in[:1]
	for _, v := range in[1:] {
		if out[len(out)-1] != v {
			out = append(out, v)
		}
	}
	return out
}

// resolveMainlineQuests 是「一键完成主线」的决策核心：给定已通过资格筛选的任务
// （eligible，**必须按 id 升序**），逐层闭合前置链，同时施加互斥门与答案门。
// 纯函数、不碰 IO，所以可以单独钉住行为。
//
// completed 会被就地扩充：调用方传进来的是"库里已 completed"，函数把本次选中的
// 任务也加进去，作为下一轮闭合的前置依据。
//
// 两把闸都在"准备标记完成"之前判：一旦落库成 completed，服务端的
// collisionsBlocked 会永远藏掉其余分支，而它的事后自愈（quest_finish.go）只处理
// accepted 行，救不回已经写成 completed 的行。
//
// 答案门为什么必须单独做、不能靠 Collisions 兜底：当前目录里这 14 个答案分支任务
// 的互斥边是残缺的 —— 3870 完全没有 [collision quest]，3873 只指向自己，
// 3874→3873 还是单向的。服务端为此硬编码了 factionBranchGroups；GM 直读源脚本，
// 只有答案段本身是完整的判据。
//
// 口径：eligible 按 id 升序，所以每个问答任务第一次出现的成员就是最小答案索引，
// 固定选它，其余成员进 blocked。结果因此确定、可复现，不会随 map 遍历顺序漂移。
func resolveMainlineQuests(index *quest.Index, defs map[uint32]catalog.QuestDefinition, eligible []uint32, completed map[uint32]bool) (selected, blocked []uint16, picks map[uint32]uint32) {
	picks = map[uint32]uint32{}
	for _, id := range eligible {
		d := defs[id]
		if len(d.Answers) == 0 {
			continue
		}
		q := d.Answers[0].Question
		if _, ok := picks[q]; !ok {
			picks[q] = d.Answers[0].Index
		}
	}
	for {
		changed := false
		for _, id := range eligible {
			if completed[id] {
				continue
			}
			entry := index.Entries[id]
			if entry == nil {
				continue
			}
			if collisionsBlocked(entry.Collisions, completed) {
				continue
			}
			if len(entry.Answers) > 0 {
				a := entry.Answers[0]
				if pick, ok := picks[a.Question]; ok && pick != a.Index {
					continue
				}
			}
			// 同一段内的前置须全部完成；重复段是可选分支，满足任一段即可。
			groups := entry.PrerequisiteGroups
			ready := len(groups) == 0
			for _, group := range groups {
				if len(group) == 0 {
					continue
				}
				complete := true
				for _, pre := range group {
					if !completed[pre] {
						complete = false
						break
					}
				}
				if complete {
					ready = true
					break
				}
			}
			if ready {
				completed[id] = true
				selected = append(selected, uint16(id))
				changed = true
			}
		}
		if !changed {
			break
		}
	}
	// 没进本次计划的一律如实报出：既包括前置没闭合的，也包括被互斥/答案门挡掉的。
	for _, id := range eligible {
		if !completed[id] {
			blocked = append(blocked, uint16(id))
		}
	}
	return selected, blocked, picks
}

// GM 跳过只修改当前目录的主线完成记录，保留日常、活动和其他职业任务。
// 不模拟任务奖励，也不伪造奥德赛通关、毕业或剧情已读标记。
func (s *server) mainlinePlan(role storage.Character, states []storage.QuestState, level byte) (mainlinePreview, error) {
	out := mainlinePreview{Level: level, Quests: []uint16{}, Blocked: []uint16{}, Before: []storage.QuestState{}}
	var state character.State
	if err := json.Unmarshal(role.State, &state); err != nil {
		return out, err
	}
	if level == 0 || level > state.Level {
		return out, fmt.Errorf("主线目标等级必须在 1 至角色当前等级之间")
	}
	data, err := gmQuestCatalog(s.paths)
	if err != nil {
		return out, err
	}
	if data.Source.SaveIdentity() != role.ConfigVersion {
		return out, fmt.Errorf("任务目录与角色版本不匹配")
	}
	professions, err := s.characterCatalog(role)
	if err != nil {
		return out, err
	}
	job := professions.Professions[role.Profession].Job
	if job == "" {
		return out, fmt.Errorf("角色职业配置缺失")
	}
	completed := map[uint32]bool{}
	prior := map[uint32]storage.QuestState{}
	for _, q := range states {
		prior[uint32(q.ID)] = q
		if q.ConfigVersion == role.ConfigVersion && q.Status == "completed" {
			completed[uint32(q.ID)] = true
		}
	}
	index := quest.BuildIndex(data)
	eligible := []uint32{}
	for _, id := range index.Ordered {
		d := data.Quests[id]
		grade := gmQuestCells(d.Script.Cells, "[grade]")
		if id == 0 || id >= 65535 || len(grade) != 1 || grade[0].Text != "[epic]" || d.MinimumLevel > uint32(level) || completed[id] {
			continue
		}
		entry := index.Entries[id]
		// 源脚本没有职业限制时适用于所有职业，不能漏掉通用主线。
		allowed := len(d.Jobs) == 0
		for _, j := range d.Jobs {
			allowed = allowed || j == "[all]" || j == job
		}
		for _, g := range entry.GrowTypes {
			if g >= 0 && g != int32(state.Advancement) {
				allowed = false
			}
		}
		if !allowed {
			continue
		}
		targetAllowed, targetUsable := gmQuestTargetAllowed(d.Script.Cells, job, state)
		if targetUsable && !targetAllowed {
			continue
		}
		if !targetUsable || !entry.GrowUsable || len(d.Pending) > 0 || (prior[id].ID != 0 && prior[id].ConfigVersion != role.ConfigVersion) {
			out.Blocked = append(out.Blocked, uint16(id))
			continue
		}
		eligible = append(eligible, id)
	}
	// 逐层闭合前置链，循环依赖及不属于本次范围的未完成前置均保留；
	// 互斥门与答案门都在 resolveMainlineQuests 里施加（见该函数的注释）。
	selected, blockedEligible, picks := resolveMainlineQuests(index, data.Quests, eligible, completed)
	out.Quests = append(out.Quests, selected...)
	out.Blocked = append(out.Blocked, blockedEligible...)
	sort.Slice(out.Quests, func(i, j int) bool { return out.Quests[i] < out.Quests[j] })
	sort.Slice(out.Blocked, func(i, j int) bool { return out.Blocked[i] < out.Blocked[j] })
	out.Blocked = dedupeUint16(out.Blocked)
	for _, id := range out.Quests {
		if q, ok := prior[uint32(id)]; ok {
			out.Before = append(out.Before, q)
		}
	}
	// 把"哪个问答任务选了哪个答案"写进回执：被答案门挡掉的分支是玩家可见的行为
	// 变化，不能只体现在 Quests 少了几条上。
	if len(picks) > 0 {
		out.AnswerPicks = make(map[uint16]uint16, len(picks))
		for q, idx := range picks {
			out.AnswerPicks[uint16(q)] = uint16(idx)
		}
	}
	proof, err := json.Marshal(struct {
		Account   int64
		Character int64
		Source    string
		State     json.RawMessage
		Plan      mainlinePreview
	}{role.AccountID, role.ID, role.ConfigVersion, role.State, out})
	if err != nil {
		return out, err
	}
	out.Signature = fmt.Sprintf("%x", sha256.Sum256(proof))
	return out, nil
}

func (s *server) previewMainline(ctx context.Context, account, id int64, level byte) (any, error) {
	role, err := s.gmRole(ctx, account, id)
	if err != nil {
		return nil, err
	}
	states, err := s.store.Quests(ctx, account, id)
	if err != nil {
		return nil, err
	}
	return s.mainlinePlan(role, states, level)
}
