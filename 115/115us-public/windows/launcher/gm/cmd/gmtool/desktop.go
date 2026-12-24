package main

import (
	"context"
	"encoding/json"
	"fmt"
	"io"
	"net/http"
	"os"
	"strconv"
	"time"
)

// Desktop RPC extends the authenticated bridge, not the public web surface.
// Account-scoped self-service sessions must never enter the full admin bridge.
func desktopAdmin(w http.ResponseWriter, r *http.Request) bool {
	if r.Header.Get("X-GM-Account-Lock") != "" {
		writeErr(w, http.StatusForbidden, "完整桌面管理需要管理员授权，不支持子GM账号")
		return false
	}
	return true
}
func (s *server) desktopCapabilities(w http.ResponseWriter, r *http.Request) {
	if !desktopAdmin(w, r) {
		return
	}
	if r.Method != http.MethodGet {
		writeErr(w, 405, "仅支持GET")
		return
	}
	writeJSON(w, map[string]any{"protocol": 2, "pvf_checksum": s.loot.Source.Checksum, "mode": "cloud-admin", "local_resources": true})
}
func desktopRemoteMethod(method string) bool {
	switch method {
	case "prepare", "overview", "characters", "character", "character.options", "character.edit", "manage",
		"inventory.status", "quests", "quests.mainline.preview", "quests.prerequisites.preview",
		"materials", "metadata", "history", "appearance.profile", "wardrobe.validate", "wardrobe.purchase", "wardrobe.equipped",
		"character.equipped", "character.fame":
		return true
	}
	return false
}
func (s *server) desktopCall(w http.ResponseWriter, r *http.Request) {
	if !desktopAdmin(w, r) {
		return
	}
	if r.Method != http.MethodPost {
		writeErr(w, 405, "仅支持POST")
		return
	}
	r.Body = http.MaxBytesReader(w, r.Body, 1<<20)
	dec := json.NewDecoder(r.Body)
	dec.DisallowUnknownFields()
	var req bridgeRequest
	if err := dec.Decode(&req); err != nil {
		writeErr(w, 400, "管理请求格式错误")
		return
	}
	if err := dec.Decode(new(any)); err != io.EOF {
		writeErr(w, 400, "请求含多余内容")
		return
	}
	if !desktopRemoteMethod(req.Method) || req.Profile != nil {
		writeErr(w, 400, "不支持的云端管理操作：%s", req.Method)
		return
	}
	// The stdio implementation has per-session mutable catalogs; serialize its
	// HTTP entry without changing existing web grant/online-refresh endpoints.
	s.desktopMu.Lock()
	defer s.desktopMu.Unlock()
	if req.Method == "appearance.profile" {
		account, _ := strconv.ParseInt(req.Query.Get("account"), 10, 64)
		character, _ := strconv.ParseInt(req.Query.Get("character"), 10, 64)
		ctx, cancel := context.WithTimeout(r.Context(), 15*time.Second)
		defer cancel()
		p, err := s.resolveRoleAppearance(ctx, account, character, req.Query.Get("job"))
		if err != nil {
			writeErr(w, 400, "%v", err)
			return
		}
		writeJSON(w, p)
		return
	}
	result, err := s.bridgeCall(req)
	if err != nil {
		writeErr(w, 400, "%v", err)
		return
	}
	writeJSON(w, result)
}
func desktopResourceMethod(method string) bool {
	switch method {
	case "items", "item", "item.icon", "item.detail", "filters",
		"appearance.preview", "appearance.share", "appearance.share.apply", "wardrobe.catalog", "wardrobe.resolve", "wardrobe.prepare":
		return true
	}
	return isDifficultyMethod(method)
}

// Invoked before any storage config/read/open/migration. This process can only
// read client resources and run the original explicit local difficulty actions.
func serveDesktopResources(p paths, iconPath string) error {
	if p.resources == nil {
		return fmt.Errorf("资源管道需要当前PVF目录")
	}
	index, _, err := LoadItemIndex(IndexOptions{
		PVFIndex: p.resources.items, Configs: p.configs, IndexPath: p.itemIndex,
		Gear: p.resources.equipment, SlotMap: loadSlotMap(p.equipmentSlots),
		JobsMap: loadJobsMap(p.equipmentJobs), RarityMap: loadRarityMap(p.itemRarity),
		NamesClient: loadNames(p.namesClient),
	})
	if err != nil {
		return err
	}
	s := &server{resourcesOnly: true, paths: p, index: index, loot: p.resources.loot,
		started: time.Now(), operator: "本地展示组件", classNames: buildClassNames(index.namesClient),
		detailMap: loadDetailMap(p.itemDetail), itemTexts: loadItemTextStore(p.itemText),
		iconMap: loadIconMap(iconPath),
	}
	return s.serveBridge(os.Stdin, os.Stdout)
}
