package admin

import (
	"encoding/json"
	"fmt"
	"os"

	"dfolauncher/gm/internal/servercompat/game/protocol"
)

// refineRules 是锻造（Refine）规则的 GM 侧投影，字段与服务端
// `internal/inventory/refine.go:36-53` 的 refineConfig 逐个对应。
//
// ★ 为什么 GM 要**读服务端的配置文件**而不是自己写死偏移与上限：
// 物品行里锻造等级那一格（record_offset）是业主实机校准的对象 —— 服务端自己也不是写死的，
// 它从 `configs/refine.json` 读（`internal/inventory/refine.go:94-103` 的 RefineRecordOffset），
// 等级上限同理（`:86-92` 的 RefineMaxLevel）。GM 读**同一份文件**，
// 业主在实机上把 record_offset 校准成别的值以后，两边同时跟着变，不会各写一个数：
// 一边写 76、另一边读 77 这种"看起来都成功、游戏里却是乱的"才是最难查的失败模式。
//
// 读不到这份文件时**整体拒绝锻造发放**（而不是退回某个默认偏移）：与服务器在规则缺失时
// 拒绝锻造（refine.go:64-68 装载失败即拒绝、材料消耗取不到就拒绝）保持同一个口径。
type refineRules struct {
	Version int `json:"version"`
	// MaxLevel 是锻造等级上限（官方 +8）。
	MaxLevel int `json:"max_level"`
	// RecordOffset 是装备 181 字节行里锻造等级那一格。
	RecordOffset int `json:"record_offset"`
}

var gmRefineRules *refineRules

// LoadRefineRules 读取服务端的 `configs/refine.json`。
//
// 校验口径与服务端 LoadRefineRules（`internal/inventory/refine.go:57-69`）一致的部分：
// 版本必须是 1，JSON 必须能解析；不同源/不完整的文件一律当作装载失败，
// 让调用方去报"取不到锻造规则"，而不是拿着半个配置去写玩家物品。
func LoadRefineRules(path string) error {
	raw, err := os.ReadFile(path)
	if err != nil {
		return err
	}
	var r refineRules
	if err = json.Unmarshal(raw, &r); err != nil {
		return fmt.Errorf("锻造规则 %s 不是合法 JSON：%w", path, err)
	}
	if r.Version != 1 {
		return fmt.Errorf("锻造规则 %s 的版本不受支持：%d", path, r.Version)
	}
	gmRefineRules = &r
	return nil
}

// RefineRulesLoaded 报告锻造规则是否已装载。
func RefineRulesLoaded() bool { return gmRefineRules != nil }

// RefineMaxLevel 返回锻造等级上限；未装载时返回 0。
//
// 0 是"拒绝"信号而不是"没有上限"：调用方必须据此拒绝发放（见 validateEquipmentInstanceItem），
// 绝不能把它当成 255 之类的宽松上限。
func RefineMaxLevel() int {
	if gmRefineRules == nil {
		return 0
	}
	if gmRefineRules.MaxLevel <= 0 {
		// 与服务端 RefineMaxLevel()（refine.go:87-92）同款兜底：配置没写上限时按官方 +8。
		return 8
	}
	return gmRefineRules.MaxLevel
}

// RefineRecordOffset 返回装备行里锻造等级那一格的偏移。
//
// <0 表示**不写入行内那一格**（只写服务端的权威状态字段），语义与服务端
// RefineRecordOffset()（`internal/inventory/refine.go:94-103`）完全一致：
// 配置缺失或偏移越界时服务端也只是不写行内镜像（`setRefineLevel`，:172-180），
// 等级本身仍以 `BagEquipment.Refine` 为准。
func RefineRecordOffset() int {
	if gmRefineRules == nil {
		return -1
	}
	if gmRefineRules.RecordOffset < 0 || gmRefineRules.RecordOffset >= protocol.CurrentItemRecordSize {
		return -1
	}
	return gmRefineRules.RecordOffset
}
