package gmapi

import (
	"dfolauncher/gm/internal/gmrules"
	"encoding/json"
	"fmt"
	"net/url"
	"os"
	"path/filepath"
	"sort"
	"strconv"
	"strings"
	"time"
)

// Rules are stored beside local.json and consumed by the difficulty DLL.
// This API never changes the account database.
//
// 方法清单（全部通过 stdio 管道的 bridgeRequest 调用，前缀 rules.）：
//
//	rules.meta      目录信息 + 能力位 + 当前规则概览（打开页签时调一次）
//	rules.get       读取规则集（含命中统计与不会生效的警告）
//	rules.save      保存规则集（body = 规则集信封）
//	rules.reset     清空规则（留 .bak）
//	rules.blank     生成一条带默认值的空规则（默认值只在后端维护一份）
//	rules.catalog   副本目录全量轻表（id/path/minLevel/category，对齐 110 的 /catalog）
//	rules.detail    单个副本的完整目录项（分类依据等，供「详情」）
//	rules.preview   按给定规则集计算命中但不落盘（对齐 110 的 /preview）
//	rules.impact    命中清单分页（query: keyword/rule/offset/limit）
//	rules.import    批量导入导出文件（body = {files:[{name,text}], dryRun?}）
//	rules.export    批量导出（返回文件名与内容）
//	rules.caps      重新读取能力位文件（补丁装上后无需重启 GM）
//
// Request 是一次 API 调用（HTTP POST /api 的 body，与启动器的 stdio 管道同构）。
type Request struct {
	Method string          `json:"method"`
	Query  url.Values      `json:"query"`
	Body   json.RawMessage `json:"body"`
}

// Call 是给 HTTP 层用的入口：把 (result, handled, err) 收窄成 (result, err)。
func (s *Server) Call(req Request) (any, error) {
	// 客户端补丁（体检/安装/卸载）先分发：见 patch.go
	if result, handled, err := s.dispatchPatch(req); handled {
		return result, err
	}
	result, handled, err := s.dispatchRules(req)
	if !handled {
		return nil, fmt.Errorf("不支持的接口：%s", req.Method)
	}
	return result, err
}

// Only the DLL controller is exposed; historical patch experiments are omitted.
func (s *Server) dispatchPatch(req Request) (any, bool, error) {
	switch req.Method {
	case "patch.liveStatus":
		return s.PatchLiveStatus(), true, nil
	case "patch.liveStart":
		v, e := s.PatchLiveStart(PatchRequest{})
		return v, true, e
	case "patch.liveStop":
		v, e := s.PatchLiveStop()
		return v, true, e
	case "patch.dllRemove":
		v, e := s.DLLRemove()
		return v, true, e
	}
	if strings.HasPrefix(req.Method, "patch.") {
		return nil, true, fmt.Errorf("不支持的DLL操作：%s", req.Method)
	}
	return nil, false, nil
}

func (s *Server) dispatchRules(req Request) (any, bool, error) {
	if !strings.HasPrefix(req.Method, "rules.") {
		return nil, false, nil
	}
	switch req.Method {
	case "rules.meta":
		result, err := s.rulesMeta()
		return result, true, err
	case "rules.get":
		result, err := s.rulesSnapshot()
		return result, true, err
	case "rules.save":
		result, err := s.rulesSave(req.Body)
		return result, true, err
	case "rules.reset":
		result, err := s.rulesReset()
		return result, true, err
	case "rules.blank":
		return map[string]any{"rule": gmrules.Blank(strings.TrimSpace(req.Query.Get("name")))}, true, nil
	case "rules.catalog":
		result, err := s.rulesCatalogList()
		return result, true, err
	case "rules.detail":
		result, err := s.rulesDungeonDetail(req.Query)
		return result, true, err
	case "rules.preview":
		result, err := s.rulesPreview(req.Body)
		return result, true, err
	case "rules.impact":
		result, err := s.rulesImpact(req.Query)
		return result, true, err
	case "rules.import":
		result, err := s.rulesImport(req.Body)
		return result, true, err
	case "rules.export":
		result, err := s.rulesExport()
		return result, true, err
	case "rules.selfcheck":
		result, err := s.rulesSelfCheck()
		return result, true, err
	case "rules.caps":
		result, err := s.rulesCaps()
		return result, true, err
	default:
		return nil, true, fmt.Errorf("不支持的副本难度操作：%s", req.Method)
	}
}

// rulesStorageDir 是规则文件、能力位与目录缓存所在的运行目录
// （local.json 同目录：runtime/storage，既不会被 git 跟踪，服务端与 GM 也都能定位）。
func (s *Server) rulesStorageDir() string {
	if s.paths.storage == "" {
		return ""
	}
	return filepath.Dir(s.paths.storage)
}

// rulesStore 返回规则文件读写入口。catalogVersion 会被写进规则文件：
// 它是副本目录指纹，导入时用来挡住「拿别处副本清单的规则往这份目录上导」。
func (s *Server) rulesStore(catalogVersion string) gmrules.Store {
	return gmrules.Store{
		Path:           filepath.Join(s.rulesStorageDir(), gmrules.FileName),
		CatalogVersion: catalogVersion,
	}
}

// rulesCatalog lazily reuses the existing GM PVF archive and caches its projection.
func (s *Server) rulesCatalog() (gmrules.Catalog, error) {
	s.rulesMu.Lock()
	defer s.rulesMu.Unlock()
	if s.rulesCatalogCache != nil {
		return *s.rulesCatalogCache, nil
	}
	var catalog gmrules.Catalog
	var err error
	if s.catalogProvider != nil {
		catalog, err = s.catalogProvider()
	} else {
		return gmrules.Catalog{}, fmt.Errorf("启动器未提供副本目录")
	}
	if err != nil {
		return gmrules.Catalog{}, err
	}
	s.rulesCatalogCache = &catalog
	return catalog, nil
}

// warmRulesCatalog 在 GM 启动阶段把目录读进内存（失败不阻断启动：
// 规则页签会在使用时再报错，物品/角色等其它功能不受影响）。
func (s *Server) warmRulesCatalog() string {
	catalog, err := s.rulesCatalog()
	if err != nil {
		return fmt.Sprintf("副本目录不可用：%v", err)
	}
	return fmt.Sprintf("副本目录已就绪：%d 个副本，指纹 %s", len(catalog.Dungeons), catalog.Version)
}

// rulesCaps 读取能力位（每次现读，补丁装上后不重启 GM 也能看到）。
func (s *Server) rulesCaps() (gmrules.CapabilityProfile, error) {
	return gmrules.CapabilityProfile{Source: "monster-fields", PatchVersion: "115-dll-0.3.0", Note: "21 项怪物属性已集成，安装并加载 DLL 后生效，关闭 GM 仍继续执行。原值为 0 的属性乘倍仍为 0；原本关闭的硬直抗性系统保持关闭。", Capabilities: gmrules.Capabilities{HP: true, UnlimitedHP: true, Movement: true, Recovery: true, CombatMultipliers: true, MonsterAI: true, MonsterAIExtra: true, BossAI: true, Hitstun: true}}, nil
}

// rulesMeta 是打开页签时的轻量信息：目录规模 + 能力位 + 规则条数。
func (s *Server) rulesMeta() (any, error) {
	catalog, err := s.rulesCatalog()
	if err != nil {
		return nil, err
	}
	caps, err := s.rulesCaps()
	if err != nil {
		return nil, err
	}
	store := s.rulesStore(catalog.Version)
	set, loadErr := store.Load()
	result := map[string]any{
		"catalog":      map[string]any{"version": catalog.Version, "count": len(catalog.Dungeons)},
		"caps":         caps,
		"capsSummary":  caps.Summary(),
		"capsLabels":   caps.Capabilities.Labels(),
		"factorFields": gmrules.FactorSpecs(),
		"ruleCount":    len(set.Rules),
		"ruleLimit":    gmrules.MaxRules,
		"path":         store.Path,
	}
	if loadErr != nil {
		result["loadWarning"] = loadErr.Error()
	}
	return result, nil
}

// rulesSnapshot 返回「规则集 + 统计 + 能力位 + 警告」，保存/重置/导入后共用。
func (s *Server) rulesSnapshot() (any, error) {
	catalog, err := s.rulesCatalog()
	if err != nil {
		return nil, err
	}
	caps, err := s.rulesCaps()
	if err != nil {
		return nil, err
	}
	store := s.rulesStore(catalog.Version)
	set, loadErr := store.Load()
	result := map[string]any{
		"set":               set,
		"summary":           set.Summarize(catalog),
		"catalog":           map[string]any{"version": catalog.Version, "count": len(catalog.Dungeons)},
		"caps":              caps,
		"capsSummary":       caps.Summary(),
		"capsLabels":        caps.Capabilities.Labels(),
		"factorFields":      gmrules.FactorSpecs(),
		"capabilityWarning": set.CapabilityWarnings(caps.Capabilities),
		"categories":        categoryOptions(),
		"path":              store.Path,
	}
	if loadErr != nil {
		result["loadWarning"] = loadErr.Error()
	}
	return result, nil
}

// categoryOptions 把分类的中文名与固定顺序交给前端，避免前端再抄一份常量。
// produced=false 表示本版不会产出这一类（115 的脚本里没有对应判据）——
// 前端不应把它放进筛选项，否则会出现「选了却永远筛不到副本」的空标签。
func categoryOptions() []map[string]any {
	out := make([]map[string]any, 0, len(gmrules.CategoryOrder))
	for _, key := range gmrules.CategoryOrder {
		out = append(out, map[string]any{
			"key":      key,
			"label":    gmrules.CategoryLabels[key],
			"produced": gmrules.CategoryProducible(key),
		})
	}
	return out
}

func (s *Server) rulesSave(body json.RawMessage) (any, error) {
	if len(body) == 0 {
		return nil, fmt.Errorf("保存规则缺少内容")
	}
	var next gmrules.Set
	if err := json.Unmarshal(body, &next); err != nil {
		return nil, fmt.Errorf("规则内容无法解析：%w", err)
	}
	catalog, err := s.rulesCatalog()
	if err != nil {
		return nil, err
	}
	store := s.rulesStore(catalog.Version)
	// revision 乐观锁：只有**已经存在**的规则文件才需要比对 ——
	// 首次保存时文件还没生成，提交的 revision 与内存空集的 revision 必然不同。
	current, err := store.Load()
	if err != nil {
		current = gmrules.NewSet(catalog.Version)
	}
	if _, statErr := os.Stat(store.Path); statErr == nil &&
		next.Revision != "" && current.Revision != "" && next.Revision != current.Revision {
		return nil, fmt.Errorf("规则已被另一处修改（当前 revision %s，提交的是 %s）：请重新读取后再改", shortRevision(current.Revision), shortRevision(next.Revision))
	}
	next.CatalogVersion = catalog.Version
	saved, err := store.Save(next)
	if err != nil {
		return nil, err
	}
	summary := saved.Summarize(catalog)
	snapshot, err := s.rulesSnapshot()
	if err != nil {
		return nil, err
	}
	if m, ok := snapshot.(map[string]any); ok {
		m["message"] = fmt.Sprintf("已保存 %d 条规则，命中 %d / %d 个副本", len(saved.Rules), summary.Matched, summary.Total)
	}
	return snapshot, nil
}

func (s *Server) rulesReset() (any, error) {
	catalog, err := s.rulesCatalog()
	if err != nil {
		return nil, err
	}
	if _, err := s.rulesStore(catalog.Version).Reset(); err != nil {
		return nil, err
	}
	snapshot, err := s.rulesSnapshot()
	if err != nil {
		return nil, err
	}
	if m, ok := snapshot.(map[string]any); ok {
		m["message"] = "已清空全部规则（上一版已备份为 .bak，需要时手动改回即可）"
	}
	return snapshot, nil
}

// queryFirst 取查询参数里的第一个值（前端统一把参数包成数组）。
func queryFirst(query map[string][]string, key string) string {
	if values, ok := query[key]; ok && len(values) > 0 {
		return values[0]
	}
	return ""
}

// catalogEntry 是给前端的**轻量**目录行，形状对齐 110 的 /catalog：
// id / path / minLevel / category，其中 minLevel 用 null 表示「源里没有这个字段」。
// 前端据此做客户端的搜索、分页与「预计命中」估算（110 也是客户端算的，
// 这样每改一次范围或勾选就能立刻出数，不必往返后端）。
type catalogEntry struct {
	ID       uint32 `json:"id"`
	Path     string `json:"path"`
	NameZH   string `json:"nameZh,omitempty"`
	MinLevel *int   `json:"minLevel"`
	Category string `json:"category"`
}

// rulesCatalogList 返回全量目录轻表 + 分类选项 + 未知等级计数。
func (s *Server) rulesCatalogList() (any, error) {
	catalog, err := s.rulesCatalog()
	if err != nil {
		return nil, err
	}
	entries := make([]catalogEntry, 0, len(catalog.Dungeons))
	counts := map[string]int{}
	unknown := 0
	for _, d := range catalog.Dungeons {
		counts[d.Category]++
		entry := catalogEntry{ID: d.ID, Path: d.Path, NameZH: d.NameZH, Category: d.Category}
		if d.MinLevelKnown {
			level := d.MinLevel
			entry.MinLevel = &level
		} else {
			unknown++
		}
		entries = append(entries, entry)
	}
	return map[string]any{
		"dungeons":       entries,
		"categories":     categoryOptions(),
		"categoryCounts": counts,
		"catalogCount":   len(catalog.Dungeons),
		"catalogVersion": catalog.Version,
		"unknownLevel":   unknown,
	}, nil
}

// rulesDungeonDetail 返回单个副本的完整目录项（分类依据 / 布局 / 世界地图槽位），
// 供界面的「详情」按需取用 —— 轻表里不带这些字段，免得每次开页签都传一兆。
func (s *Server) rulesDungeonDetail(query map[string][]string) (any, error) {
	catalog, err := s.rulesCatalog()
	if err != nil {
		return nil, err
	}
	raw := strings.TrimSpace(queryFirst(query, "id"))
	id, parseErr := strconv.ParseUint(raw, 10, 32)
	if parseErr != nil {
		return nil, fmt.Errorf("副本 ID 不合法：%q", raw)
	}
	for _, d := range catalog.Dungeons {
		if d.ID == uint32(id) {
			return map[string]any{"dungeon": d}, nil
		}
	}
	return nil, fmt.Errorf("当前目录里没有副本 %d", id)
}

// rulesPreview 按**给定**的规则集算一遍命中，但不落盘（对齐 110 的 /preview）。
// 界面的「③ 确认保存」用它做「服务端按顺序计算」的预览 —— 正是这一步让使用者
// 明白：这条规则最终会接管哪些副本、哪些会被更靠前的规则拿走。
func (s *Server) rulesPreview(body json.RawMessage) (any, error) {
	if len(body) == 0 {
		return nil, fmt.Errorf("预览缺少规则内容")
	}
	var req struct {
		Rules []gmrules.Rule `json:"rules"`
	}
	if err := json.Unmarshal(body, &req); err != nil {
		return nil, fmt.Errorf("规则内容无法解析：%w", err)
	}
	catalog, err := s.rulesCatalog()
	if err != nil {
		return nil, err
	}
	set := gmrules.Set{SchemaVersion: gmrules.SchemaVersion, Rules: req.Rules}
	set.KeepOneEnabled("")
	return map[string]any{
		"matches": set.Impact(catalog),
		"summary": set.Summarize(catalog),
		"total":   len(catalog.Dungeons),
	}, nil
}

func (s *Server) rulesImpact(query map[string][]string) (any, error) {
	catalog, err := s.rulesCatalog()
	if err != nil {
		return nil, err
	}
	set, loadErr := s.rulesStore(catalog.Version).Load()
	if loadErr != nil {
		return nil, loadErr
	}
	get := func(key string) string {
		if values, ok := query[key]; ok && len(values) > 0 {
			return values[0]
		}
		return ""
	}
	matches := set.Impact(catalog)
	summary := set.Summarize(catalog)
	filtered := gmrules.FilterMatches(matches, get("keyword"), get("rule"))
	offset, _ := strconv.Atoi(get("offset"))
	limit, _ := strconv.Atoi(get("limit"))
	if limit <= 0 || limit > 200 {
		limit = 50
	}
	if offset < 0 {
		offset = 0
	}
	var page []gmrules.Match
	if offset < len(filtered) {
		end := offset + limit
		if end > len(filtered) {
			end = len(filtered)
		}
		page = filtered[offset:end]
	}
	return map[string]any{
		"total":      len(filtered),
		"matched":    summary.Matched,
		"all":        len(matches),
		"offset":     offset,
		"limit":      limit,
		"matches":    page,
		"byRule":     summary.ByRule,
		"byCategory": summary.ByCategory,
	}, nil
}

// rulesImportBody 是批量导入的请求体：文件以文本形式传，避免前端为编码多绕一层。
type rulesImportBody struct {
	Files []struct {
		Name string `json:"name"`
		Text string `json:"text"`
	} `json:"files"`
	// AllowCatalogMismatch 由界面在「这份文件是按另一份副本目录写的」确认后置为真。
	AllowCatalogMismatch bool `json:"allowCatalogMismatch"`
	// DryRun 为真时只做校验与预演（返回报告与将要追加的规则名），不写盘。
	// 界面用它实现 110 的「导入预览 → 确认追加」两步流程。
	DryRun bool `json:"dryRun"`
}

func (s *Server) rulesImport(body json.RawMessage) (any, error) {
	var req rulesImportBody
	if err := json.Unmarshal(body, &req); err != nil {
		return nil, fmt.Errorf("导入请求无法解析：%w", err)
	}
	if len(req.Files) == 0 {
		return nil, fmt.Errorf("请选择要导入的规则文件")
	}
	catalog, err := s.rulesCatalog()
	if err != nil {
		return nil, err
	}
	caps, err := s.rulesCaps()
	if err != nil {
		return nil, err
	}
	store := s.rulesStore(catalog.Version)
	current, err := store.Load()
	if err != nil {
		return nil, err
	}
	files := make([][]byte, 0, len(req.Files))
	for _, f := range req.Files {
		files = append(files, []byte(f.Text))
	}
	next, report, err := store.ImportAppend(current, files, caps.Capabilities, gmrules.ImportOptions{AllowCatalogMismatch: req.AllowCatalogMismatch})
	if err != nil {
		return nil, err
	}
	// 追加导入的规则里，点名了当前目录不存在的副本 —— 这类规则不会命中任何东西，
	// 必须明确列出来，否则使用者会以为「导进来了就生效了」。
	index := catalog.Index()
	missing := map[uint32]bool{}
	for i := len(current.Rules); i < len(next.Rules); i++ {
		rule := next.Rules[i]
		for _, id := range append(append([]uint32{}, rule.DungeonIDs...), rule.ExcludedIDs...) {
			if _, ok := index[id]; !ok {
				missing[id] = true
			}
		}
	}
	if len(missing) > 0 {
		ids := make([]int, 0, len(missing))
		for id := range missing {
			ids = append(ids, int(id))
		}
		sort.Ints(ids)
		shown := ids
		suffix := ""
		if len(shown) > 10 {
			suffix = fmt.Sprintf(" …（共 %d 个）", len(shown))
			shown = shown[:10]
		}
		report.Warnings = append(report.Warnings, fmt.Sprintf("以下副本 ID 在当前目录里不存在，相关规则不会命中它们：%v%s", shown, suffix))
	}
	// 预演：把「会追加什么」原样返回，但不落盘（110 的「导入预览 → 确认追加」）。
	if req.DryRun {
		names := make([]string, 0, len(next.Rules)-len(current.Rules))
		enabled := 0
		for i := len(current.Rules); i < len(next.Rules); i++ {
			names = append(names, next.Rules[i].Name)
			if next.Rules[i].Enabled {
				enabled++
			}
		}
		return map[string]any{
			"dryRun":            true,
			"report":            report,
			"importedNames":     names,
			"importedEnabled":   enabled,
			"currentCount":      len(current.Rules),
			"nextCount":         len(next.Rules),
			"ruleLimit":         gmrules.MaxRules,
			"capabilityWarning": next.CapabilityWarnings(caps.Capabilities),
			"message": fmt.Sprintf("预演：将追加 %d 条规则（其中启用 %d 条），导入后共 %d / %d 条。",
				report.Imported, enabled, len(next.Rules), gmrules.MaxRules),
		}, nil
	}
	next.CatalogVersion = catalog.Version
	saved, err := store.Save(next)
	if err != nil {
		return nil, err
	}
	snapshot, err := s.rulesSnapshot()
	if err != nil {
		return nil, err
	}
	if m, ok := snapshot.(map[string]any); ok {
		m["report"] = report
		m["message"] = fmt.Sprintf("已追加导入 %d 条规则（当前共 %d 条）", report.Imported, len(saved.Rules))
	}
	return snapshot, nil
}

func (s *Server) rulesExport() (any, error) {
	catalog, err := s.rulesCatalog()
	if err != nil {
		return nil, err
	}
	store := s.rulesStore(catalog.Version)
	set, err := store.Load()
	if err != nil {
		return nil, err
	}
	// 导出文件里的目录指纹一律取当前目录：这样导出的文件必然能被本机再导入，
	// 也能让接收方一眼看出规则是按哪一份副本清单写的。
	set.CatalogVersion = catalog.Version
	data, err := store.Export(set)
	if err != nil {
		return nil, err
	}
	name := "dungeon-rules-" + time.Now().Format("20060102-150405") + ".json"
	return map[string]any{"fileName": name, "text": string(data), "ruleCount": len(set.Rules)}, nil
}

// rulesSelfCheck 是给「验证」用的一次性体检：把规则文件、副本目录、能力位、
// 备份与异常项一次性列清楚，进游戏的人不用猜「到底是没保存、还是保存了不生效」。
type rulesSelfCheck struct {
	Path           string `json:"path"`
	Exists         bool   `json:"exists"`
	Size           int64  `json:"size"`
	ModifiedUnix   int64  `json:"modifiedUnix"`
	Revision       string `json:"revision"`
	RuleCount      int    `json:"ruleCount"`
	EnabledCount   int    `json:"enabledCount"`
	MatchedCount   int    `json:"matchedCount"`
	CatalogCount   int    `json:"catalogCount"`
	CatalogVersion string `json:"catalogVersion"`
	// CatalogVersionCurrent 是当前副本目录的指纹；与文件里的不一致时说明规则是按另一份目录写的。
	CatalogVersionCurrent string `json:"catalogVersionCurrent"`
	CatalogMatch          bool   `json:"catalogMatch"`
	CapsSummary           string `json:"capsSummary"`
	CapsPresent           bool   `json:"capsPresent"`
	CapsDevicePath        string `json:"capsPath"`
	// Backups 列出 .bak / .bak.prev 是否存在及大小（能不能回滚）。
	Backups   map[string]int64 `json:"backups"`
	StaleLock bool             `json:"staleLock"`
	Problems  []string         `json:"problems"`
	Notes     []string         `json:"notes"`
}

func (s *Server) rulesSelfCheck() (any, error) {
	catalog, err := s.rulesCatalog()
	if err != nil {
		return nil, err
	}
	caps, err := s.rulesCaps()
	if err != nil {
		return nil, err
	}
	store := s.rulesStore(catalog.Version)
	report := rulesSelfCheck{
		Path:                  store.Path,
		CatalogCount:          len(catalog.Dungeons),
		CatalogVersion:        "",
		CatalogVersionCurrent: catalog.Version,
		CapsSummary:           caps.Summary(),
		CapsPresent:           caps.Present(),
		CapsDevicePath:        gmrules.CapsPath(s.rulesStorageDir()),
		Backups:               map[string]int64{},
	}
	if info, statErr := os.Stat(store.Path); statErr == nil {
		report.Exists = true
		report.Size = info.Size()
		report.ModifiedUnix = info.ModTime().Unix()
	} else if !os.IsNotExist(statErr) {
		report.Problems = append(report.Problems, fmt.Sprintf("规则文件无法访问：%v", statErr))
	} else {
		report.Notes = append(report.Notes, "还没有保存过规则（文件不存在）。在页签里新建规则并点「保存规则」即可生成。")
	}
	for _, suffix := range []string{gmrules.BackupSuffix, gmrules.BackupSuffix + ".prev"} {
		if info, statErr := os.Stat(store.Path + suffix); statErr == nil {
			report.Backups[suffix] = info.Size()
		}
	}
	if _, statErr := os.Stat(store.Path + gmrules.LockSuffix); statErr == nil {
		report.StaleLock = true
		report.Problems = append(report.Problems, "存在 .lock 文件：可能有另一个 GM 窗口正在写入，或上一次写入被强杀（2 分钟后会自动接管）。")
	}

	set, loadErr := store.Load()
	if loadErr != nil {
		report.Problems = append(report.Problems, loadErr.Error())
	}
	report.Revision = shortRevision(set.Revision)
	report.RuleCount = len(set.Rules)
	report.CatalogVersion = set.CatalogVersion
	report.CatalogMatch = strings.EqualFold(strings.TrimSpace(set.CatalogVersion), strings.TrimSpace(catalog.Version))
	for i := range set.Rules {
		if set.Rules[i].Enabled {
			report.EnabledCount++
		}
	}
	if report.Exists && report.RuleCount == 0 {
		report.Notes = append(report.Notes, "规则文件里 0 条规则：脚本会保存空集（等价于不接管任何副本）。")
	}
	if report.Exists && !report.CatalogMatch {
		report.Notes = append(report.Notes, "规则文件里的副本目录指纹与当前不同：规则仍在生效（命中按当前目录重算），但说明它当初是按另一份目录写的。")
	}
	if report.RuleCount > 0 {
		if err := (&set).ValidateRules(); err != nil {
			report.Problems = append(report.Problems, "结构校验未通过："+err.Error())
		}
		report.MatchedCount = set.Summarize(catalog).Matched
	}
	if warnings := set.CapabilityWarnings(caps.Capabilities); len(warnings) > 0 {
		report.Notes = append(report.Notes, fmt.Sprintf("有 %d 条规则用到了当前客户端补丁不支持的能力（保存允许、暂时不生效）。", len(warnings)))
	}
	if !caps.Present() {
		report.Notes = append(report.Notes, "未检测到客户端难度补丁（没有 runtime/storage/dungeon-rules.caps.json）：规则可以编辑/保存/导出，但游戏里不会生效。")
	}
	return map[string]any{
		"report":  report,
		"rules":   set.Rules,
		"path":    store.Path,
		"message": selfCheckMessage(report),
	}, nil
}

// selfCheckMessage 把体检结果压成一句话，方便直接显示在提示条上。
func selfCheckMessage(report rulesSelfCheck) string {
	state := "文件已生成"
	if !report.Exists {
		state = "尚未保存过规则"
	}
	if len(report.Problems) > 0 {
		return fmt.Sprintf("自检发现 %d 个问题：%s", len(report.Problems), report.Problems[0])
	}
	return fmt.Sprintf("自检通过：%s，%d 条规则（启用 %d），命中 %d / %d 个副本。", state, report.RuleCount, report.EnabledCount, report.MatchedCount, report.CatalogCount)
}

// shortRevision 只用于错误信息里的人类可读缩写。
func shortRevision(revision string) string {
	if len(revision) <= 8 {
		return revision
	}
	return revision[:8]
}
