package main

import (
	"context"
	"dfolauncher/gm/internal/dbx"
	"dfolauncher/gm/internal/servercompat/catalog"
	"dfolauncher/gm/internal/servercompat/character"
	"dfolauncher/gm/internal/servercompat/progression"
	"dfolauncher/gm/internal/servercompat/savecontract"
	"dfolauncher/gm/internal/servercompat/storage"
	"encoding/json"
	"errors"
	"fmt"
	"path/filepath"
	"sort"
	"strings"
)

type characterEdit struct {
	ID        string `json:"id"`
	Account   int64  `json:"account"`
	Character int64  `json:"character"`
	Action    string `json:"action"`
	Value     uint32 `json:"value"`
	Reason    string `json:"reason"`
	Stage     *byte  `json:"stage,omitempty"`
}

func (s *server) editCharacter(ctx context.Context, raw json.RawMessage) (any, error) {
	var req characterEdit
	if json.Unmarshal(raw, &req) != nil || req.Account <= 0 || req.Character <= 0 || req.Value == 0 || len(req.ID) < 16 || len(req.ID) > 100 || !strings.HasPrefix(req.ID, "launcher-") || strings.TrimSpace(req.Reason) == "" {
		return nil, fmt.Errorf("角色修改参数无效")
	}
	switch req.Action {
	case "sp", "tp", "level", "advancement", "awakening", "profession", "equipment.unlock":
	default:
		return nil, fmt.Errorf("不支持的角色操作")
	}
	release, err := s.store.HoldAdminGuard(ctx, true)
	if err != nil {
		return nil, err
	}
	defer release()
	details := map[string]any{"action": req.Action, "value": req.Value, "reason": req.Reason}
	if req.Action == "profession" {
		if req.Stage == nil || *req.Stage > 3 || req.Value > 15 {
			return nil, fmt.Errorf("请选择有效的转职分支和觉醒阶段")
		}
		details["stage"] = *req.Stage
	}
	reason, _ := json.Marshal(details)
	g := storage.Grant{ID: req.ID, AccountID: req.Account, Character: req.Character, Operator: s.operator, Reason: string(reason)}
	var prior storage.Grant
	var previous []byte
	err = s.store.DB.QueryRow(ctx, dbx.Portable(`SELECT request FROM admin_grants WHERE grant_id=$1`).
		Op("读回发放请求"), req.ID).Scan(&previous)
	if err != nil && !errors.Is(err, dbx.ErrNoRows) {
		return nil, err
	}
	if err == nil {
		if json.Unmarshal(previous, &prior) != nil || prior.AccountID != g.AccountID || prior.Character != g.Character || prior.Reason != g.Reason || prior.Gold != 0 || prior.Cera != 0 || len(prior.Items) != 0 {
			return nil, fmt.Errorf("流水号已用于不同操作")
		}
	}
	result, err := s.store.ApplyGrant(ctx, g, func(role storage.Character) (json.RawMessage, json.RawMessage, error) {
		var state character.State
		if err := json.Unmarshal(role.State, &state); err != nil {
			return nil, nil, err
		}
		var updated json.RawMessage
		var err error
		if req.Action == "sp" || req.Action == "tp" {
			field, points := "skill_points", state.SkillPoints
			if req.Action == "tp" {
				field, points = "technique_points", state.TechniquePoints
			}
			for i := range points {
				if req.Value > 65535-uint32(points[i]) {
					return nil, nil, fmt.Errorf("技能点超过存档上限")
				}
				points[i] += uint16(req.Value)
			}
			var fields map[string]json.RawMessage
			if err = json.Unmarshal(role.State, &fields); err != nil {
				return nil, nil, err
			}
			fields[field], _ = json.Marshal(points)
			updated, err = json.Marshal(fields)
		} else if req.Action == "equipment.unlock" {
			// 与角色入城 EquipmentSlotFlags 的辅助装备、魔法石、耳环位保持一致。
			if req.Value & ^uint32(0x13) != 0 {
				return nil, nil, fmt.Errorf("只能开启辅助装备、魔法石和耳环栏")
			}
			var fields map[string]json.RawMessage
			if err = json.Unmarshal(role.State, &fields); err != nil || fields == nil {
				return nil, nil, fmt.Errorf("角色存档格式无效")
			}
			var flags byte
			if raw, ok := fields["equipment_slot_flags"]; ok {
				if err = json.Unmarshal(raw, &flags); err != nil {
					return nil, nil, err
				}
			}
			fields["equipment_slot_flags"], _ = json.Marshal(flags | byte(req.Value))
			updated, err = json.Marshal(fields)
		} else {
			professions, e := s.characterCatalog(role)
			if e != nil {
				return nil, nil, e
			}
			svc := &character.Service{Catalog: professions}
			switch req.Action {
			case "profession":
				stage := *req.Stage
				if state.Level < [4]byte{0, 50, 75, 100}[stage] {
					return nil, nil, fmt.Errorf("所选觉醒需要达到 %d 级", [4]byte{0, 50, 75, 100}[stage])
				}
				if len(professions.Professions[role.Profession].AdvancementGrowth[byte(req.Value)]) == 0 {
					return nil, nil, fmt.Errorf("当前职业不支持该转职分支")
				}
				current := role
				start := state.Awakening
				if state.Advancement != byte(req.Value) {
					current.State, err = svc.ApplyAdvancement(role, byte(req.Value))
					if err != nil {
						return nil, nil, err
					}
					start = 0
				} else if stage < start {
					return nil, nil, fmt.Errorf("当前分支不能降低已完成的觉醒阶段")
				}
				if stage > start {
					svc.Learning, err = s.learningCatalog(role.ConfigVersion)
					if err != nil {
						return nil, nil, err
					}
					for next := start + 1; next <= stage; next++ {
						current.State, err = svc.ApplyAwakening(current, next)
						if err != nil {
							return nil, nil, err
						}
					}
				}
				updated = current.State
			case "advancement":
				if req.Value > 15 {
					return nil, nil, fmt.Errorf("转职分支必须在 1 至 15 之间")
				}
				if byte(req.Value) == state.Advancement {
					updated = role.State
				} else {
					updated, err = svc.ApplyAdvancement(role, byte(req.Value))
				}
			case "awakening":
				if req.Value > 3 {
					return nil, nil, fmt.Errorf("觉醒阶段必须在 1 至 3 之间")
				}
				if state.Advancement == 0 {
					return nil, nil, fmt.Errorf("请先完成转职")
				}
				if req.Value < uint32(state.Awakening) {
					return nil, nil, fmt.Errorf("不能降低已完成的觉醒阶段")
				}
				if state.Level < [4]byte{0, 50, 75, 100}[req.Value] {
					return nil, nil, fmt.Errorf("所选觉醒需要达到 %d 级", [4]byte{0, 50, 75, 100}[req.Value])
				}
				svc.Learning, err = s.learningCatalog(role.ConfigVersion)
				if err == nil {
					updated = role.State
					current := role
					for stage := state.Awakening + 1; stage <= byte(req.Value); stage++ {
						current.State = updated
						updated, err = svc.ApplyAwakening(current, stage)
						if err != nil {
							break
						}
					}
				}
			case "level":
				p, e := s.progressionCatalog()
				if e != nil {
					return nil, nil, e
				}
				rules, e := progression.LoadRules(filepath.Join(s.paths.configs, "experience.compat90.json"))
				if e != nil {
					return nil, nil, e
				}
				if req.Value <= uint32(state.Level) || req.Value > uint32(rules.LevelCap) || req.Value < 2 || int(req.Value)-2 >= len(p.Thresholds) {
					return nil, nil, fmt.Errorf("目标等级必须高于当前等级且不超过服务器上限")
				}
				target := p.Thresholds[req.Value-2]
				if target < state.Experience {
					return nil, nil, fmt.Errorf("当前经验已超过目标等级，请先检查存档")
				}
				grown, _, e := (&character.ProgressionService{Catalog: p, Professions: professions, Rules: rules}).ApplyGain(role, target-state.Experience)
				updated, err = grown.State, e
			}
		}
		if err != nil {
			return nil, nil, err
		}
		receipt, err := json.Marshal(map[string]any{"action": req.Action, "value": req.Value, "stage": req.Stage, "before": role.State, "after": updated})
		return updated, receipt, err
	})
	if err != nil {
		return nil, err
	}
	return map[string]any{"ok": true, "applied": result.Applied, "grant_id": req.ID, "message": "角色修改已保存，重新选择角色后生效"}, nil
}

// 按账号和角色双重定位，供独立 GM 的只读预览使用。
func (s *server) gmRole(ctx context.Context, account, id int64) (storage.Character, error) {
	var role storage.Character
	if account <= 0 || id <= 0 {
		return role, fmt.Errorf("请选择账号和角色")
	}
	err := s.store.DB.QueryRow(ctx, dbx.Portable(`SELECT id,account_id,wire_id,name,profession,create_request,config_version,state FROM characters WHERE account_id=$1 AND id=$2 AND deleted_at IS NULL`).
		Op("读取角色存档"), account, id).Scan(&role.ID, &role.AccountID, &role.WireID, &role.Name, &role.Profession, &role.Request, &role.ConfigVersion, &role.State)
	return role, err
}

func (s *server) characterOptions(ctx context.Context, account, id int64) (any, error) {
	role, err := s.gmRole(ctx, account, id)
	if err != nil {
		return nil, err
	}
	professions, err := s.characterCatalog(role)
	if err != nil {
		return nil, err
	}
	branches := []int{}
	for branch, growth := range professions.Professions[role.Profession].AdvancementGrowth {
		if branch > 0 && branch <= 15 && len(growth) > 0 {
			branches = append(branches, int(branch))
		}
	}
	sort.Ints(branches)
	branchNames := map[int]string{}
	stages := map[int][]byte{}
	for _, branch := range branches {
		branchNames[branch] = fmt.Sprintf("分支 %d", branch)
		if names := gmProfessionNames[role.Profession]; role.ConfigVersion == savecontract.Identity() && branch < len(names) && names[branch] != "" {
			branchNames[branch] = names[branch]
		}
		stages[branch] = []byte{0}
		for stage := byte(1); stage <= 3; stage++ {
			grants := professions.Professions[role.Profession].AwakeningSkills[byte(branch)][stage]
			if len(grants) == 0 || len(grants)%2 != 0 {
				break
			}
			stages[branch] = append(stages[branch], stage)
		}
	}
	rules, err := s.odysseyCatalog()
	if err != nil {
		return nil, err
	}
	flags, err := (&character.Service{Odyssey: rules}).EquipmentSlotFlags(role)
	if err != nil {
		return nil, err
	}
	return map[string]any{"branches": branches, "branch_names": branchNames, "awakening_stages": stages, "equipment_slot_flags": flags}, nil
}

// 显示名称按当前源各 .chr 的 [growtype name] 顺序及 string/character.uv.str 翻译。
// 仅用于中文展示；分支开放与觉醒技能仍由角色目录决定，未知占位分支保留编号。
var gmProfessionNames = map[byte][]string{
	0:  {"鬼剑士", "剑魂", "鬼泣", "狂战士", "阿修罗", "剑影"},
	1:  {"格斗家", "气功师", "散打", "街霸", "柔道家"},
	2:  {"神枪手", "漫游枪手", "枪炮师", "机械师", "弹药专家", "合金战士"},
	3:  {"魔法师", "元素师", "召唤师", "战斗法师", "魔道学者", "小魔女"},
	4:  {"圣职者", "圣骑士", "蓝拳圣使", "驱魔师", "复仇者"},
	5:  {"神枪手", "漫游枪手", "枪炮师", "机械师", "弹药专家", "协战师"},
	6:  {"暗夜使者", "刺客", "死灵术士", "忍者", "影舞者"},
	7:  {"格斗家", "气功师", "散打", "街霸", "柔道家"},
	8:  {"魔法师", "元素爆破师", "冰结师", "血法师", "逐风者", "次元行者"},
	9:  {"黑暗武士", "黑暗武士", "黑暗武士", "黑暗武士", "黑暗武士", "黑暗武士"},
	10: {"缔造者", "缔造者", "缔造者", "缔造者", "缔造者", "缔造者"},
	11: {"鬼剑士", "驭剑士", "暗殿骑士", "契魔者", "流浪武士", "刃影"},
	12: {"守护者", "精灵骑士", "混沌魔灵", "帕拉丁", "龙骑士"},
	13: {"魔枪士", "征战者", "决战者", "狩猎者", "暗枪士"},
	14: {"圣职者", "圣骑士", "异端审判者", "巫女", "诱魔者"},
	15: {"枪剑士", "暗刃", "特工", "战线佣兵", "源能专家"},
	16: {"弓箭手", "缪斯", "旅人", "猎人", "妖护使", "奇美拉"},
}

func (s *server) characterCatalog(role storage.Character) (catalog.Characters, error) {
	if s.paths.resources != nil {
		var state character.State
		if err := json.Unmarshal(role.State, &state); err != nil {
			return catalog.Characters{}, err
		}
		data := s.paths.resources.professions
		prof, ok := data.Professions[role.Profession]
		if data.Source.SaveIdentity() != role.ConfigVersion || !ok || prof.RawSHA256 != state.SourceSHA256 {
			return catalog.Characters{}, fmt.Errorf("当前 PVF 职业目录与角色存档不匹配，已拒绝修改")
		}
		return data, nil
	}
	files, err := filepath.Glob(filepath.Join(s.paths.configs, "characters.*.json"))
	if err != nil {
		return catalog.Characters{}, err
	}
	// 正式配置包含完整觉醒技能；同源旧试验版可能只有转职，不能按文件名字母顺序优先采用。
	files = append([]string{filepath.Join(s.paths.configs, "characters.skycastle-release.json")}, files...)
	var state character.State
	if err = json.Unmarshal(role.State, &state); err != nil {
		return catalog.Characters{}, err
	}
	for _, file := range files {
		data, err := catalog.LoadCharacters(file)
		if err != nil || data.Source.SaveIdentity() != role.ConfigVersion {
			continue
		}
		if prof, ok := data.Professions[role.Profession]; ok && prof.RawSHA256 == state.SourceSHA256 {
			return data, nil
		}
	}
	return catalog.Characters{}, fmt.Errorf("未找到与角色存档匹配的职业目录，已拒绝修改")
}
