package catalog

import (
	"dfolauncher/gm/internal/servercompat/catalog/pvf"
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
)

// OdysseySource 是「奥德赛系目录来自哪一份归档」的身份令牌。
//
// 2026-10-01（next146，与服务端同步）：由 const 改为 var + SetOdysseySource。
// 原因：GM 直读的是**玩家当前客户端** Script.pvf，归档身份是构建产物——同一份内容
// 重新打包就会换哈希（实测 7ef2db59… → be95d64e…，aradodyssey.etc 内容一字未变）。
// 若此处钉死历史常量，换过客户端/汉化/单机补丁后整族奥德赛门禁会在装配阶段全数失败，
// 实机首个撞墙点就是 `Odyssey source mismatch`（截图现场）。
//
// 装配阶段由 loadGMResourceCatalogs 调用 SetOdysseySource(当次归档 checksum) 覆盖；
// 未调用（旧 JSON 目录模式）时保持历史常量，行为不变。
var OdysseySource = "7ef2db59331f7e5b18b2f250b8b907526bf2c94b17a7312036cf599644d88e80"

// odysseyDefinitionSHA256 是 aradodyssey.etc 的**内容**哈希：它决定谁在什么等级
// 拿到什么，属于语义形状，与归档打包方式无关，必须保持钉死。
const odysseyDefinitionSHA256 = "638e71ab8fdc84b4be28db8ca3302fd1dfe689a9b771907514297edee4b8c8e8"

// SetOdysseySource 把奥德赛源身份切到当次实际归档 checksum。
// 只接受 64 位 hex；非法值忽略（保持历史常量），避免把空串/短串当作身份。
func SetOdysseySource(checksum string) {
	if len(checksum) != 64 {
		return
	}
	for i := 0; i < len(checksum); i++ {
		c := checksum[i]
		if (c < '0' || c > '9') && (c < 'a' || c > 'f') && (c < 'A' || c > 'F') {
			return
		}
	}
	OdysseySource = checksum
}

// OdysseyGraduateRewardTemplate pins the [complete reward info] [reward]
// template: the booster box a graduated character receives once.
const OdysseyGraduateRewardTemplate uint32 = 10420561

type OdysseyGrowth struct {
	Source              string                  `json:"source"`
	Definition          ScriptRecord            `json:"definition"`
	Items               map[uint32]ScriptRecord `json:"items"`
	ClearLevels         map[uint32]byte         `json:"-"`
	EntryLevels         map[uint32]byte         `json:"-"`
	Gifts               map[byte]uint32         `json:"-"`
	EquipmentSlotLevels map[uint16]byte         `json:"-"`
	Rewards             *OdysseyRewards         `json:"-"`
	// Quests mirrors the [quest clear]/[remove clear quest]/[show quest]/
	// [branch quest] tables of the same .etc file (graduation mainline plan).
	Quests *OdysseyQuests `json:"-"`
	// GraduateReward is the [complete reward info] [reward] template: the
	// booster box granted once a character graduates (P3 subitem 8).
	GraduateReward uint32 `json:"-"`
}

func LoadOdysseyGrowth(path string) (*OdysseyGrowth, error) {
	b, e := os.ReadFile(path)
	if e != nil {
		return nil, e
	}
	var r OdysseyGrowth
	if e = json.Unmarshal(b, &r); e != nil {
		return nil, e
	}
	return finalizeOdysseyGrowth(r, filepath.Join(filepath.Dir(path), "odyssey-rewards-release.json"))
}

// GM 只读解锁规则与旧目录共用校验，不依赖导出的奖励文件。
func finalizeOdysseyGrowth(r OdysseyGrowth, rewardsPath string) (*OdysseyGrowth, error) {
	// 归档身份与内容身份分开报错：前者是构建产物，只要求与当次归档一致；
	// 后者决定结算语义，仍然严格钉死。这样现场一眼能看出是「换了打包」还是「改了规则」。
	if r.Source != OdysseySource {
		return nil, fmt.Errorf("Odyssey source mismatch: 归档=%s 期望=%s", r.Source, OdysseySource)
	}
	if r.Definition.SHA256 != odysseyDefinitionSHA256 {
		return nil, fmt.Errorf("Odyssey definition mismatch: 定义=%s 期望=%s", r.Definition.SHA256, odysseyDefinitionSHA256)
	}
	r.ClearLevels = map[uint32]byte{}
	r.EntryLevels = map[uint32]byte{}
	r.Gifts = map[byte]uint32{}
	r.EquipmentSlotLevels = map[uint16]byte{}
	// 同一动作可能在毕业前再次出现，取首次解锁等级，不覆盖为后续补齐等级。
	actions := r.Definition.Cells
	active := false
	for i := 0; i < len(actions); i++ {
		if actions[i].Text == "[level action]" {
			active = true
			continue
		}
		if actions[i].Text == "[/level action]" {
			active = false
		}
		if !active || actions[i].Text != "[action data]" {
			continue
		}
		i++
		if i >= len(actions) || actions[i].Type != 0 || actions[i].Value < 1 || actions[i].Value > 115 {
			return nil, fmt.Errorf("奥德赛等级动作缺少有效等级")
		}
		level := byte(actions[i].Value)
		for i++; i < len(actions) && actions[i].Text != "[/action data]"; i++ {
			slot := map[string]uint16{"unlock support": 22, "unlock magic stone": 23, "unlock earring": 25}[actions[i].Text]
			if slot != 0 && (r.EquipmentSlotLevels[slot] == 0 || level < r.EquipmentSlotLevels[slot]) {
				r.EquipmentSlotLevels[slot] = level
			}
		}
	}
	if len(r.EquipmentSlotLevels) != 3 {
		return nil, fmt.Errorf("奥德赛装备栏解锁规则不完整")
	}
	for _, name := range []string{"[grow up level on dungeon clear]", "[dungeon list by level]", "[reward info]"} {
		c := sectionCells(r.Definition.Cells, name)
		if len(c) == 0 || len(c)%2 != 0 {
			return nil, fmt.Errorf("invalid Odyssey table %s", name)
		}
		for i := 0; i < len(c); i += 2 {
			a, b := c[i], c[i+1]
			if a.Type != 0 || b.Type != 0 || a.Value <= 0 || b.Value <= 0 {
				return nil, fmt.Errorf("invalid Odyssey pair")
			}
			if name == "[grow up level on dungeon clear]" {
				if b.Value > 115 || r.ClearLevels[uint32(a.Value)] != 0 {
					return nil, fmt.Errorf("invalid clear level")
				}
				r.ClearLevels[uint32(a.Value)] = byte(b.Value)
			} else {
				if a.Value > 115 {
					return nil, fmt.Errorf("invalid reward/entry level")
				}
				if name == "[reward info]" {
					if r.Gifts[byte(a.Value)] != 0 {
						return nil, fmt.Errorf("duplicate gift level")
					}
					r.Gifts[byte(a.Value)] = uint32(b.Value)
				} else {
					if r.EntryLevels[uint32(b.Value)] != 0 {
						return nil, fmt.Errorf("duplicate dungeon")
					}
					r.EntryLevels[uint32(b.Value)] = byte(a.Value)
				}
			}
		}
	}
	if len(r.ClearLevels) != 50 || len(r.EntryLevels) != 50 || len(r.Gifts) != 3 {
		return nil, fmt.Errorf("incomplete Odyssey tables")
	}
	for id, target := range r.ClearLevels {
		if r.EntryLevels[id] == 0 || target <= r.EntryLevels[id] {
			return nil, fmt.Errorf("invalid Odyssey level progression")
		}
	}
	for _, id := range r.Gifts {
		if r.Items[id].SHA256 == "" {
			return nil, fmt.Errorf("missing Odyssey gift script")
		}
	}
	if rewardsPath != "" {
		rewards, err := LoadOdysseyRewards(rewardsPath, &r)
		if err != nil && !os.IsNotExist(err) {
			return nil, err
		}
		r.Rewards = rewards
	}
	// Graduation reward: the [complete reward info] [reward] template must be
	// a real [booster info] box script, distinct from every level gift.
	graduate, e := sectionRewardTemplate(r.Definition.Cells, "[complete reward info]")
	if e != nil {
		return nil, e
	}
	r.GraduateReward = graduate
	script, ok := r.Items[graduate]
	if !ok || script.SHA256 == "" {
		return nil, fmt.Errorf("missing Odyssey graduation reward script %d", graduate)
	}
	if !hasToken(script.Cells, "[booster info]") {
		return nil, fmt.Errorf("Odyssey graduation reward %d is not a [booster info] box", graduate)
	}
	for _, gift := range r.Gifts {
		if gift == graduate {
			return nil, fmt.Errorf("Odyssey graduation reward duplicates level gift %d", gift)
		}
	}
	// Quest tables: parsed and pinned against the source shape; see
	// odyssey_quests.go for the exact assertions.
	r.Quests, e = loadOdysseyQuests(r.Definition.Cells)
	if e != nil {
		return nil, e
	}
	return &r, nil
}

// sectionRewardTemplate extracts the template id that follows the [reward]
// tag inside the named section.
func sectionRewardTemplate(cells []pvf.Token, name string) (uint32, error) {
	start, end, ok := findSectionBounds(cells, name)
	if !ok {
		return 0, fmt.Errorf("missing Odyssey section %s", name)
	}
	for i := start + 1; i < end; i++ {
		if cells[i].Type == 3 && cells[i].Text == "[reward]" {
			if i+1 >= end || cells[i+1].Type != 0 || cells[i+1].Value <= 0 {
				return 0, fmt.Errorf("invalid [reward] inside %s", name)
			}
			return uint32(cells[i+1].Value), nil
		}
	}
	return 0, fmt.Errorf("missing [reward] inside %s", name)
}

func hasToken(cells []pvf.Token, text string) bool {
	for _, c := range cells {
		if c.Type == 3 && c.Text == text {
			return true
		}
	}
	return false
}
