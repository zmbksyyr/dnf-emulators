// [115US-NEW:drop-rate] 二开新增（上游基线无此文件）
package main

// 5051 爆率控制选项卡（2026-10-20）。
//
// 读写共享文件 configs/drop-rates.json —— 网关每 2 秒检查文件修改时间，变化即热生效，
// 无需重启网关（见 wireprobe drop_rates.go）。
//
// 白名单命中时覆盖全局；百分比 100 = 1.00 倍，0 = 不改变（等价 1.00 倍）。

import (
	"encoding/json"
	"fmt"
	"net/http"
	"os"
	"strings"
)

// dropRatesPath 是爆率配置的固定位置（相对网关工作目录，部署与本地一致）。
const dropRatesPath = "configs/drop-rates.json"

// dropRatesFile 是磁盘上的 JSON 形状（与 wireprobe drop_rates.go 同步维护）。
type dropRatesFile struct {
	Comment     string `json:"comment,omitempty"`
	ItemPercent uint32 `json:"item_percent"`
	GoldPercent uint32 `json:"gold_percent"`
	Whitelist   []struct {
		CharacterID int64  `json:"character_id"`
		Name        string `json:"name,omitempty"` // 仅供 GM 后台展示，wireprobe 不读
		ItemPercent uint32 `json:"item_percent"`
		GoldPercent uint32 `json:"gold_percent"`
	} `json:"whitelist,omitempty"`
}

// readDropRates 读当前持久化配置；文件缺失返回零值。
func readDropRates() (dropRatesFile, error) {
	var f dropRatesFile
	raw, err := os.ReadFile(dropRatesPath)
	if err != nil {
		if os.IsNotExist(err) {
			return f, nil
		}
		return f, fmt.Errorf("读取爆率配置失败：%v", err)
	}
	if err := json.Unmarshal(raw, &f); err != nil {
		return f, fmt.Errorf("爆率配置 JSON 损坏：%v", err)
	}
	return f, nil
}

// writeDropRates 持久化配置（保留 comment 字段）。
func writeDropRates(f dropRatesFile) error {
	if f.Comment == "" {
		f.Comment = "5051 爆率控制：物品/金币倍率与角色白名单（100 = 1.00 倍，0 = 不改变）"
	}
	raw, err := json.MarshalIndent(f, "", "  ")
	if err != nil {
		return fmt.Errorf("序列化爆率配置失败：%v", err)
	}
	if err := os.MkdirAll("configs", 0o755); err != nil {
		return fmt.Errorf("创建 configs 目录失败：%v", err)
	}
	tmp := dropRatesPath + ".tmp"
	if err := os.WriteFile(tmp, raw, 0o644); err != nil {
		return fmt.Errorf("写入爆率配置失败：%v", err)
	}
	if err := os.Rename(tmp, dropRatesPath); err != nil {
		return fmt.Errorf("替换爆率配置失败：%v", err)
	}
	return nil
}

// handleDropRateGet GET /api/drop-rate —— 读当前配置（含白名单角色名展示）。
func (s *server) handleDropRateGet(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeErr(w, http.StatusMethodNotAllowed, "仅支持 GET")
		return
	}
	f, err := readDropRates()
	if err != nil {
		writeErr(w, http.StatusInternalServerError, "%v", err)
		return
	}
	// 白名单里的 name 是展示用的快照，启动时按当前库补一次。
	for i, entry := range f.Whitelist {
		if entry.Name == "" {
			if _, _, err := s.launcher.FindCharacterByName(r.Context(), fmt.Sprintf("%d", entry.CharacterID)); err == nil {
				_ = i // 找到但 name 为空时不回写（保持配置最小）
			}
		}
	}
	launcherJSON(w, 200, map[string]any{
		"ok":           true,
		"item_percent": f.ItemPercent,
		"gold_percent": f.GoldPercent,
		"whitelist":    f.Whitelist,
	})
}

// handleDropRateSave POST /api/drop-rate {item_percent, gold_percent} —— 保存全局倍率。
func (s *server) handleDropRateSave(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodPost {
		writeErr(w, http.StatusMethodNotAllowed, "仅支持 POST")
		return
	}
	var req struct {
		ItemPercent uint32 `json:"item_percent"`
		GoldPercent uint32 `json:"gold_percent"`
	}
	if err := json.NewDecoder(r.Body).Decode(&req); err != nil {
		writeErr(w, http.StatusBadRequest, "请求格式错误：%v", err)
		return
	}
	f, err := readDropRates()
	if err != nil {
		writeErr(w, http.StatusInternalServerError, "%v", err)
		return
	}
	f.ItemPercent = req.ItemPercent
	f.GoldPercent = req.GoldPercent
	if err := writeDropRates(f); err != nil {
		writeErr(w, http.StatusInternalServerError, "%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "message": "已保存（网关 2 秒内热生效）"})
}

// handleDropRateWhitelistAdd POST /api/drop-rate/whitelist {character_name, item_percent, gold_percent}
// 按角色名查库解析 ID，加入或更新白名单。
func (s *server) handleDropRateWhitelistAdd(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodPost {
		writeErr(w, http.StatusMethodNotAllowed, "仅支持 POST")
		return
	}
	var req struct {
		CharacterName string `json:"character_name"`
		ItemPercent   uint32 `json:"item_percent"`
		GoldPercent   uint32 `json:"gold_percent"`
	}
	if err := json.NewDecoder(r.Body).Decode(&req); err != nil {
		writeErr(w, http.StatusBadRequest, "请求格式错误：%v", err)
		return
	}
	req.CharacterName = strings.TrimSpace(req.CharacterName)
	if req.CharacterName == "" {
		writeErr(w, http.StatusBadRequest, "角色名不能为空")
		return
	}
	characterID, _, err := s.launcher.FindCharacterByName(r.Context(), req.CharacterName)
	if err != nil {
		writeErr(w, http.StatusNotFound, "%v", err)
		return
	}
	f, err := readDropRates()
	if err != nil {
		writeErr(w, http.StatusInternalServerError, "%v", err)
		return
	}
	// 同角色已存在时覆盖（更新）。
	found := false
	for i, entry := range f.Whitelist {
		if entry.CharacterID == characterID {
			f.Whitelist[i].ItemPercent = req.ItemPercent
			f.Whitelist[i].GoldPercent = req.GoldPercent
			f.Whitelist[i].Name = req.CharacterName
			found = true
			break
		}
	}
	if !found {
		f.Whitelist = append(f.Whitelist, struct {
			CharacterID int64  `json:"character_id"`
			Name        string `json:"name,omitempty"`
			ItemPercent uint32 `json:"item_percent"`
			GoldPercent uint32 `json:"gold_percent"`
		}{CharacterID: characterID, Name: req.CharacterName, ItemPercent: req.ItemPercent, GoldPercent: req.GoldPercent})
	}
	if err := writeDropRates(f); err != nil {
		writeErr(w, http.StatusInternalServerError, "%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "message": fmt.Sprintf("已保存：%s（ID %d）", req.CharacterName, characterID)})
}

// handleDropRateWhitelistRemove POST /api/drop-rate/whitelist/remove {character_id} —— 移除白名单条目。
func (s *server) handleDropRateWhitelistRemove(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodPost {
		writeErr(w, http.StatusMethodNotAllowed, "仅支持 POST")
		return
	}
	var req struct {
		CharacterID int64 `json:"character_id"`
	}
	if err := json.NewDecoder(r.Body).Decode(&req); err != nil {
		writeErr(w, http.StatusBadRequest, "请求格式错误：%v", err)
		return
	}
	f, err := readDropRates()
	if err != nil {
		writeErr(w, http.StatusInternalServerError, "%v", err)
		return
	}
	out := f.Whitelist[:0]
	for _, entry := range f.Whitelist {
		if entry.CharacterID != req.CharacterID {
			out = append(out, entry)
		}
	}
	f.Whitelist = out
	if err := writeDropRates(f); err != nil {
		writeErr(w, http.StatusInternalServerError, "%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "message": "已移除"})
}
