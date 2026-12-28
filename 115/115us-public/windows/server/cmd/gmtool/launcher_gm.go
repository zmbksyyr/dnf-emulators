// [115US-NEW:gm-subaccount] 二开新增（上游基线无此文件）
package main

// GM 工具：账号操作（改密码/改名/查角色）+ 角色编辑（等级/金币）+ 点券发放。
// 全部走 launcher.*Store 直改 SQLite，角色在线时改动需要重新登录才生效。

import (
	"net/http"
	"strings"
)

// ---------- 账号操作 ----------

// handleGMAccountFind GET /api/gm/account/find?username=X
// 按用户名精确查账号 id（避免 GM 工具依赖 account scope 的全量列表接口）。
func (s *server) handleGMAccountFind(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeErr(w, http.StatusMethodNotAllowed, "仅支持 GET")
		return
	}
	username := strings.TrimSpace(r.URL.Query().Get("username"))
	if username == "" {
		writeErr(w, 400, "缺少 username 参数")
		return
	}
	id, _, found, err := s.launcher.FindAccount(r.Context(), username)
	if err != nil {
		writeErr(w, 500, "查询账号失败：%v", err)
		return
	}
	if !found {
		writeErr(w, 404, "账号不存在")
		return
	}
	cera, _ := s.launcher.AccountCeraBalance(r.Context(), id)
	launcherJSON(w, 200, map[string]any{"ok": true, "account_id": id, "username": username, "cera": cera})
}

// handleGMAccountPassword POST /api/gm/account/password {username, new_password}
// 直接重置指定游戏账号的登录密码（hash 走 hashLauncherPassword）。
func (s *server) handleGMAccountPassword(w http.ResponseWriter, r *http.Request) {
	var req struct {
		Username    string `json:"username"`
		NewPassword string `json:"new_password"`
	}
	if !dashboardRequest(w, r, http.MethodPost, &req) {
		return
	}
	req.Username = strings.TrimSpace(req.Username)
	if !validUsername(req.Username) {
		writeErr(w, 400, "用户名格式不正确")
		return
	}
	if len(req.NewPassword) < 6 {
		writeErr(w, 400, "新密码至少 6 位")
		return
	}
	if _, _, found, err := s.launcher.FindAccount(r.Context(), req.Username); err != nil {
		writeErr(w, 500, "查询账号失败：%v", err)
		return
	} else if !found {
		writeErr(w, 404, "账号不存在")
		return
	}
	if err := s.launcher.UpdateAccountPassword(r.Context(), req.Username, hashLauncherPassword(req.NewPassword)); err != nil {
		writeErr(w, 500, "修改密码失败：%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "message": "密码已重置"})
}

// handleGMAccountRename POST /api/gm/account/rename {old_username, new_username}
// 修改游戏账号用户名。注意：同名子GM（gm_sub_accounts）不会联动改。
func (s *server) handleGMAccountRename(w http.ResponseWriter, r *http.Request) {
	var req struct {
		OldUsername string `json:"old_username"`
		NewUsername string `json:"new_username"`
	}
	if !dashboardRequest(w, r, http.MethodPost, &req) {
		return
	}
	req.OldUsername = strings.TrimSpace(req.OldUsername)
	req.NewUsername = strings.TrimSpace(req.NewUsername)
	if !validUsername(req.OldUsername) || !validUsername(req.NewUsername) {
		writeErr(w, 400, "用户名需为 3-20 位字母/数字/下划线")
		return
	}
	if req.OldUsername == req.NewUsername {
		writeErr(w, 400, "新旧用户名相同")
		return
	}
	if _, _, found, err := s.launcher.FindAccount(r.Context(), req.NewUsername); err != nil {
		writeErr(w, 500, "查询新用户名失败：%v", err)
		return
	} else if found {
		writeErr(w, 409, "新用户名已被占用")
		return
	}
	if err := s.launcher.RenameAccount(r.Context(), req.OldUsername, req.NewUsername); err != nil {
		writeErr(w, 500, "改名失败：%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "message": "用户名已修改"})
}

// ---------- 角色查询/编辑 ----------

// handleGMCharacters GET /api/gm/characters?account_id=N
// 返回账号下所有角色（含已删除），带金币/等级/创建时间。
func (s *server) handleGMCharacters(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeErr(w, http.StatusMethodNotAllowed, "仅支持 GET")
		return
	}
	accountID := atoiDefault(r.URL.Query().Get("account_id"), 0)
	if accountID <= 0 {
		writeErr(w, 400, "缺少或不合法的 account_id 参数")
		return
	}
	chars, err := s.launcher.GMCharacters(r.Context(), int64(accountID))
	if err != nil {
		writeErr(w, 500, "查询角色失败：%v", err)
		return
	}
	cera, _ := s.launcher.AccountCeraBalance(r.Context(), int64(accountID))
	launcherJSON(w, 200, map[string]any{
		"ok": true, "account_id": accountID, "cera": cera,
		"characters": chars, "count": len(chars),
	})
}

// handleGMCharacterLevel POST /api/gm/character/level {character_id, level}
// 仅改 state.level 数值；不重算 attributes（游戏内重新登录后才显示新等级）。
func (s *server) handleGMCharacterLevel(w http.ResponseWriter, r *http.Request) {
	var req struct {
		CharacterID int64 `json:"character_id"`
		Level       int   `json:"level"`
	}
	if !dashboardRequest(w, r, http.MethodPost, &req) {
		return
	}
	if req.CharacterID <= 0 {
		writeErr(w, 400, "角色 id 必须为正整数")
		return
	}
	if err := s.launcher.SetCharacterLevel(r.Context(), req.CharacterID, req.Level); err != nil {
		writeErr(w, 400, "%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "message": "等级已修改（角色重新登录后生效）"})
}

// handleGMCharacterGold POST /api/gm/character/gold {character_id, gold}
// 把角色背包金币设置为绝对值（0 到 4294967295）。
func (s *server) handleGMCharacterGold(w http.ResponseWriter, r *http.Request) {
	var req struct {
		CharacterID int64  `json:"character_id"`
		Gold        uint64 `json:"gold"`
	}
	if !dashboardRequest(w, r, http.MethodPost, &req) {
		return
	}
	if req.CharacterID <= 0 {
		writeErr(w, 400, "角色 id 必须为正整数")
		return
	}
	if err := s.launcher.SetCharacterGold(r.Context(), req.CharacterID, req.Gold); err != nil {
		writeErr(w, 400, "%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "message": "金币已设置"})
}

// ---------- 点券发放 ----------

// handleGMCeraGrant POST /api/gm/cera/grant {account_id, amount, reason}
// 给账号加点券（amount 为正）或扣点券（amount 为负）。返回新余额。
func (s *server) handleGMCeraGrant(w http.ResponseWriter, r *http.Request) {
	var req struct {
		AccountID int64  `json:"account_id"`
		Amount    int64  `json:"amount"`
		Reason    string `json:"reason"`
	}
	if !dashboardRequest(w, r, http.MethodPost, &req) {
		return
	}
	if req.AccountID <= 0 {
		writeErr(w, 400, "账号 id 必须为正整数")
		return
	}
	if req.Amount == 0 {
		writeErr(w, 400, "点券数量不能为 0")
		return
	}
	// 上限保护：单次 ±10 亿
	const maxDelta = 1_000_000_000
	if req.Amount > maxDelta || req.Amount < -maxDelta {
		writeErr(w, 400, "单次点券数量绝对值不能超过 %d", maxDelta)
		return
	}
	sess := sessionFromCtx(r.Context())
	_ = sess // 审计暂不入库（admin_grants 表归属旧 Store 路径）；后续可补
	newBal, err := s.launcher.GrantCera(r.Context(), req.AccountID, req.Amount)
	if err != nil {
		writeErr(w, 400, "%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{
		"ok": true, "account_id": req.AccountID, "delta": req.Amount,
		"balance": newBal, "message": "点券已发放",
	})
}
