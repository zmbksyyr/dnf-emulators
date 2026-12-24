// [115US-NEW:cdk] 二开新增（上游基线无此文件）
package main

// A21 对齐：CDK 扩展接口（批次管理 + 码生成器 + 兑换记录）。

import (
	"crypto/rand"
	"encoding/csv"
	"encoding/json"
	"fmt"
	"net/http"
	"strconv"
	"strings"
	"time"

	"dfolan/internal/database"
)

// ---------- 码生成器 ----------

// CodeSpec 描述批次码的格式（来自 cdk_batches 列）。
type CodeSpec struct {
	Prefix    string
	Suffix    string
	RandomLen int
	GroupSize int
	Charset   int // 0=去易混大写+数字, 1=全大写+数字, 2=纯数字
}

// generateCDKCodes 生成 count 个不重复码（本批次内 map 去重）。
// 注意：仅保证本次生成内不重复；与历史码的全局唯一性靠 DB UNIQUE 约束兜底。
func generateCDKCodes(spec CodeSpec, count int) ([]string, error) {
	if spec.RandomLen <= 0 {
		spec.RandomLen = 16
	}
	if spec.RandomLen > 64 {
		spec.RandomLen = 64
	}
	if spec.GroupSize < 0 {
		spec.GroupSize = 0
	}
	if spec.GroupSize > spec.RandomLen {
		spec.GroupSize = 0
	}
	var alphabet string
	switch spec.Charset {
	case 1:
		alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789"
	case 2:
		alphabet = "0123456789"
	default: // 0: 去易混
		alphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789"
	}
	seen := make(map[string]struct{}, count)
	out := make([]string, 0, count)
	buf := make([]byte, spec.RandomLen)
	maxAttempts := count * 20 // 防御：随机空间不足时避免死循环
	attempts := 0
	for len(out) < count {
		attempts++
		if attempts > maxAttempts {
			return nil, fmt.Errorf("生成码随机空间不足（%d 位字符集 %d 无法支撑 %d 个唯一码）", spec.RandomLen, spec.Charset, count)
		}
		if _, err := rand.Read(buf); err != nil {
			return nil, err
		}
		var sb strings.Builder
		sb.WriteString(spec.Prefix)
		for i := 0; i < spec.RandomLen; i++ {
			sb.WriteByte(alphabet[int(buf[i])%len(alphabet)])
			if spec.GroupSize > 0 && (i+1)%spec.GroupSize == 0 && i != spec.RandomLen-1 {
				sb.WriteByte('-')
			}
		}
		sb.WriteString(spec.Suffix)
		code := sb.String()
		if _, dup := seen[code]; dup {
			continue
		}
		seen[code] = struct{}{}
		out = append(out, code)
	}
	return out, nil
}

// ---------- 请求/响应 DTO ----------

// cdkBatchCreateReq 对应 POST /api/cdk/batches 的请求体。
type cdkBatchCreateReq struct {
	Name     string `json:"name"`
	Note     string `json:"note"`
	Rewards  []struct {
		Template int64  `json:"template"`
		Amount   int64  `json:"amount"`
		Title    string `json:"title"`
		Body     string `json:"body"`
	} `json:"rewards"`
	Gold          int64  `json:"gold"`
	Cera          int64  `json:"cera"`
	MailTitle     string `json:"mail_title"`
	Count         int    `json:"count"`
	MaxUses       int    `json:"max_uses"`
	PerAccount    int    `json:"per_account"`
	PerCharacter  int    `json:"per_character"`
	ValidFrom     string `json:"valid_from"` // RFC3339 或 "2006-01-02 15:04:05" 或 "2006-01-02T15:04"
	ValidTo       string `json:"valid_to"`
	MinLevel      int    `json:"min_level"`
	MaxLevel      int    `json:"max_level"`
	Jobs          string `json:"jobs"`
	AnnounceMode  int    `json:"announce_mode"`
	AnnounceStyle int    `json:"announce_style"`
	AnnounceText  string `json:"announce_text"`
	CodePrefix    string `json:"code_prefix"`
	CodeSuffix    string `json:"code_suffix"`
	RandomLen     int    `json:"random_len"`
	GroupSize     int    `json:"group_size"`
	Charset       int    `json:"charset"`
	Enabled       *bool  `json:"enabled"` // 默认 true
}

// parseFlexibleTime 接受 RFC3339 / "2006-01-02 15:04:05" / "2006-01-02T15:04" / "2006-01-02"。
func parseFlexibleTime(s string) (*time.Time, error) {
	s = strings.TrimSpace(s)
	if s == "" {
		return nil, nil
	}
	layouts := []string{
		time.RFC3339,
		"2006-01-02 15:04:05",
		"2006-01-02T15:04",
		"2006-01-02 15:04",
		"2006-01-02",
	}
	for _, layout := range layouts {
		if t, err := time.ParseInLocation(layout, s, time.Local); err == nil {
			return &t, nil
		}
	}
	return nil, fmt.Errorf("时间格式不支持：%q", s)
}

// toBatchDTO 把请求体映射到 database.CDKBatch。
func (r *cdkBatchCreateReq) toBatchDTO() (*database.CDKBatch, error) {
	if strings.TrimSpace(r.Name) == "" {
		return nil, fmt.Errorf("批次名称不能为空")
	}
	if r.Count <= 0 || r.Count > 100000 {
		return nil, fmt.Errorf("数量需在 1-100000 之间")
	}
	if r.Gold < 0 {
		return nil, fmt.Errorf("金币不能为负")
	}
	if r.Cera < 0 {
		return nil, fmt.Errorf("点券不能为负")
	}
	rewards := make([]database.CDKReward, len(r.Rewards))
	for i, rw := range r.Rewards {
		if rw.Template <= 0 || rw.Amount <= 0 {
			return nil, fmt.Errorf("奖励模板或数量必须为正数")
		}
		rewards[i] = database.CDKReward{Template: rw.Template, Amount: rw.Amount, Title: rw.Title, Body: rw.Body}
	}
	if len(rewards) == 0 && r.Gold == 0 && r.Cera == 0 {
		return nil, fmt.Errorf("奖励物品、金币与点券不能同时为空")
	}
	if r.MaxUses <= 0 {
		r.MaxUses = 1
	}
	vf, err := parseFlexibleTime(r.ValidFrom)
	if err != nil {
		return nil, fmt.Errorf("生效时间: %w", err)
	}
	vt, err := parseFlexibleTime(r.ValidTo)
	if err != nil {
		return nil, fmt.Errorf("失效时间: %w", err)
	}
	if vf != nil && vt != nil && vt.Before(*vf) {
		return nil, fmt.Errorf("失效时间早于生效时间")
	}
	enabled := true
	if r.Enabled != nil {
		enabled = *r.Enabled
	}
	b := &database.CDKBatch{
		Name:          strings.TrimSpace(r.Name),
		Rewards:       rewards,
		Note:          r.Note,
		Enabled:       enabled,
		MailTitle:     r.MailTitle,
		Gold:          r.Gold,
		Cera:          r.Cera,
		MaxUses:       r.MaxUses,
		PerAccount:    r.PerAccount,
		PerCharacter:  r.PerCharacter,
		ValidFrom:     vf,
		ValidTo:       vt,
		MinLevel:      r.MinLevel,
		MaxLevel:      r.MaxLevel,
		Jobs:          strings.TrimSpace(r.Jobs),
		AnnounceMode:  r.AnnounceMode,
		AnnounceStyle: r.AnnounceStyle,
		AnnounceText:  r.AnnounceText,
		CodePrefix:    r.CodePrefix,
		CodeSuffix:    r.CodeSuffix,
		RandomLen:     r.RandomLen,
		GroupSize:     r.GroupSize,
		Charset:       r.Charset,
	}
	return b, nil
}

// codeSpec 从批次结构提取码格式（用于追加生成）。
func codeSpecOf(b *database.CDKBatch) CodeSpec {
	return CodeSpec{
		Prefix:    b.CodePrefix,
		Suffix:    b.CodeSuffix,
		RandomLen: b.RandomLen,
		GroupSize: b.GroupSize,
		Charset:   b.Charset,
	}
}

// ---------- Handler：批次操作 ----------

// handleCDKBatchToggle POST /api/cdk/batch/toggle {id, enabled}
func (s *server) handleCDKBatchToggle(w http.ResponseWriter, r *http.Request) {
	var req struct {
		ID      int64 `json:"id"`
		Enabled bool  `json:"enabled"`
	}
	if !dashboardRequest(w, r, http.MethodPost, &req) {
		return
	}
	if req.ID <= 0 {
		writeErr(w, 400, "批次 id 必须为正整数")
		return
	}
	if err := s.launcher.ToggleCDKBatch(r.Context(), req.ID, req.Enabled); err != nil {
		writeErr(w, 500, "切换失败：%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true})
}

// handleCDKBatchDelete POST /api/cdk/batch/delete {id}
func (s *server) handleCDKBatchDelete(w http.ResponseWriter, r *http.Request) {
	var req struct {
		ID int64 `json:"id"`
	}
	if !dashboardRequest(w, r, http.MethodPost, &req) {
		return
	}
	if req.ID <= 0 {
		writeErr(w, 400, "批次 id 必须为正整数")
		return
	}
	if err := s.launcher.DeleteCDKBatch(r.Context(), req.ID); err != nil {
		writeErr(w, 400, "%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true})
}

// handleCDKBatchAppend POST /api/cdk/batch/append {id, count}
// 按批次原码格式追加生成 count 个码。
func (s *server) handleCDKBatchAppend(w http.ResponseWriter, r *http.Request) {
	var req struct {
		ID    int64 `json:"id"`
		Count int   `json:"count"`
	}
	if !dashboardRequest(w, r, http.MethodPost, &req) {
		return
	}
	if req.ID <= 0 || req.Count <= 0 || req.Count > 100000 {
		writeErr(w, 400, "批次 id 与数量必须为正数（数量上限 100000）")
		return
	}
	b, err := s.launcher.GetCDKBatch(r.Context(), req.ID)
	if err != nil {
		writeErr(w, 404, "批次不存在：%v", err)
		return
	}
	codes, err := generateCDKCodes(codeSpecOf(b), req.Count)
	if err != nil {
		writeErr(w, 500, "生成码失败：%v", err)
		return
	}
	if err := s.launcher.AppendCDKCodes(r.Context(), req.ID, codes); err != nil {
		writeErr(w, 500, "追加失败：%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "added": len(codes)})
}

// handleCDKBatchImport POST /api/cdk/batch/import {id, codes:[...]}
// 用户粘贴自定义码（每行一个或 JSON 数组）。
func (s *server) handleCDKBatchImport(w http.ResponseWriter, r *http.Request) {
	var req struct {
		ID    int64    `json:"id"`
		Codes []string `json:"codes"`
	}
	if !dashboardRequest(w, r, http.MethodPost, &req) {
		return
	}
	if req.ID <= 0 {
		writeErr(w, 400, "批次 id 必须为正整数")
		return
	}
	codes := make([]string, 0, len(req.Codes))
	seen := map[string]struct{}{}
	for _, c := range req.Codes {
		c = strings.ToUpper(strings.TrimSpace(c))
		if c == "" {
			continue
		}
		if len(c) > 128 {
			writeErr(w, 400, "单个码长度不能超过 128 字符")
			return
		}
		if _, dup := seen[c]; dup {
			continue
		}
		seen[c] = struct{}{}
		codes = append(codes, c)
	}
	if len(codes) == 0 {
		writeErr(w, 400, "码列表为空")
		return
	}
	if len(codes) > 100000 {
		writeErr(w, 400, "单次导入上限 100000 个")
		return
	}
	inserted, skipped, err := s.launcher.ImportCDKCodes(r.Context(), req.ID, codes)
	if err != nil {
		writeErr(w, 500, "导入失败：%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "inserted": inserted, "skipped": skipped})
}

// handleCDKBatchExport GET /api/cdk/batch/export?id=N&status=unused
// 导出 CSV（带 UTF-8 BOM 方便 Excel 打开）。
func (s *server) handleCDKBatchExport(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeErr(w, http.StatusMethodNotAllowed, "仅支持 GET")
		return
	}
	id, _ := strconv.ParseInt(r.URL.Query().Get("id"), 10, 64)
	if id <= 0 {
		writeErr(w, 400, "id 必须为正整数")
		return
	}
	status := r.URL.Query().Get("status")
	b, err := s.launcher.GetCDKBatch(r.Context(), id)
	if err != nil {
		writeErr(w, 404, "批次不存在")
		return
	}
	// 上限 100000 防内存爆
	codes, _, err := s.launcher.ListCDKCodesPaged(r.Context(), id, status, 1, 100000)
	if err != nil {
		writeErr(w, 500, "读取码失败：%v", err)
		return
	}
	filename := fmt.Sprintf("cdk_batch_%d_%s.csv", id, time.Now().Format("20060102_150405"))
	w.Header().Set("Content-Type", "text/csv; charset=utf-8")
	w.Header().Set("Content-Disposition", fmt.Sprintf(`attachment; filename="%s"`, filename))
	_, _ = w.Write([]byte{0xEF, 0xBB, 0xBF}) // UTF-8 BOM
	cw := csv.NewWriter(w)
	_ = cw.Write([]string{"code", "status", "uses", "used_by", "used_at", "batch", "note"})
	for _, c := range codes {
		usedAt := ""
		if c.UsedAt != nil {
			usedAt = c.UsedAt.Format("2006-01-02 15:04:05")
		}
		_ = cw.Write([]string{c.Code, c.Status, strconv.Itoa(c.Uses), c.UsedBy, usedAt, b.Name, b.Note})
	}
	cw.Flush()
}

// handleCDKCodesPaged GET /api/cdk/codes/paged?batch_id=N&status=&page=&size=
func (s *server) handleCDKCodesPaged(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeErr(w, http.StatusMethodNotAllowed, "仅支持 GET")
		return
	}
	batchID, _ := strconv.ParseInt(r.URL.Query().Get("batch_id"), 10, 64)
	if batchID <= 0 {
		writeErr(w, 400, "batch_id 必须为正整数")
		return
	}
	status := r.URL.Query().Get("status")
	page, _ := strconv.Atoi(r.URL.Query().Get("page"))
	size, _ := strconv.Atoi(r.URL.Query().Get("size"))
	codes, total, err := s.launcher.ListCDKCodesPaged(r.Context(), batchID, status, page, size)
	if err != nil {
		writeErr(w, 500, "读取码列表失败：%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "codes": codes, "total": total, "page": page, "size": size})
}

// handleCDKRedemptions GET /api/cdk/redemptions?batch_id=&code=&account=&page=&size=
func (s *server) handleCDKRedemptions(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeErr(w, http.StatusMethodNotAllowed, "仅支持 GET")
		return
	}
	batchID, _ := strconv.ParseInt(r.URL.Query().Get("batch_id"), 10, 64)
	code := r.URL.Query().Get("code")
	account := r.URL.Query().Get("account")
	page, _ := strconv.Atoi(r.URL.Query().Get("page"))
	size, _ := strconv.Atoi(r.URL.Query().Get("size"))
	list, total, err := s.launcher.ListCDKRedemptions(r.Context(), batchID, code, account, page, size)
	if err != nil {
		writeErr(w, 500, "读取兑换记录失败：%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "redemptions": list, "total": total, "page": page, "size": size})
}

// handleCDKBatchDetail GET /api/cdk/batch?id=N
func (s *server) handleCDKBatchDetail(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeErr(w, http.StatusMethodNotAllowed, "仅支持 GET")
		return
	}
	id, _ := strconv.ParseInt(r.URL.Query().Get("id"), 10, 64)
	if id <= 0 {
		writeErr(w, 400, "id 必须为正整数")
		return
	}
	b, err := s.launcher.GetCDKBatch(r.Context(), id)
	if err != nil {
		writeErr(w, 404, "批次不存在")
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "batch": b})
}

// 避免 import 未使用告警（json 在 DTO 标签里用到）。
var _ = json.Marshal
