package main

import (
	"bytes"
	"dfolauncher/gm/internal/npkicon"
	"encoding/base64"
	"encoding/json"
	"fmt"
	"image/png"
	"os"
	"path/filepath"
	"runtime"
	"runtime/debug"
	"sort"
	"strconv"
	"strings"
	"sync"
	"time"
)

// iconMap 是离线生成的"物品 → 图标"紧凑映射。
//
// 之所以离线生成：读 PVF 需要把整份内层 PVF（约 760MB）载入内存，
// 而 GM 工具是常驻进程，不该为了看图标扛这个内存；映射表本身只有几 MB。
//
//	images：去重后的图集路径（如 item/stackable/consumption_2.img）
//	items ：按物品 ID 升序的三元组流 —— 物品ID、图集下标、帧号
type iconMap struct {
	ImagePacks2 string   `json:"image_packs2"`
	Images      []string `json:"images"`
	Items       []int64  `json:"items"`

	once sync.Once
	hit  int
	miss int
}

func auditAvatarNPK(dir string) error {
	files, err := filepath.Glob(filepath.Join(dir, "*character*avatar*.NPK"))
	if err != nil {
		return err
	}
	if len(files) == 0 {
		return fmt.Errorf("目录中没有时装资源包")
	}
	images, frames, failed := 0, 0, 0
	reasons := map[string]int{}
	for i, path := range files {
		a, err := npkicon.OpenArchive(path)
		if err != nil {
			return err
		}
		for _, name := range a.Names() {
			raw, ok := a.Read(name)
			if !ok {
				return fmt.Errorf("资源读取失败：%s", name)
			}
			images++
			n, err := npkicon.AuditIMG(raw)
			frames += n
			if err != nil {
				failed++
				reasons[err.Error()]++
				if reasons[err.Error()] <= 2 {
					fmt.Printf("失败 %s：%v\n", name, err)
				}
			}
		}
		fmt.Printf("已检查 %d/%d 包，%d 张贴图，%d 帧，失败 %d 张\n", i+1, len(files), images, frames, failed)
	}
	if failed > 0 {
		return fmt.Errorf("%d 张贴图未通过", failed)
	}
	return nil
}

// iconOf 查某个物品的图标位置。
func (m *iconMap) iconOf(id int64) (string, int, bool) {
	if m == nil || len(m.Items) < 3 {
		return "", 0, false
	}
	lo, hi := 0, len(m.Items)/3
	for lo < hi {
		mid := (lo + hi) / 2
		v := m.Items[mid*3]
		switch {
		case v == id:
			idx := m.Items[mid*3+1]
			if idx < 0 || int(idx) >= len(m.Images) {
				return "", 0, false
			}
			return m.Images[idx], int(m.Items[mid*3+2]), true
		case v < id:
			lo = mid + 1
		default:
			hi = mid
		}
	}
	return "", 0, false
}

// loadIconMap 读取映射表（缺失时返回 nil，图标功能自动降级为占位图）。
func loadIconMap(path string) *iconMap {
	raw, err := os.ReadFile(path)
	if err != nil {
		return nil
	}
	var m iconMap
	if err := json.Unmarshal(raw, &m); err != nil {
		return nil
	}
	return &m
}

// iconStore 包一层 npkicon 缓存，让 server 结构体不必直接依赖该包。
type iconStore struct{ cache *npkicon.Cache }

// iconCacheDir 是图标 PNG 的落盘缓存目录（只缓存真正看过的那些）。
func iconCacheDir(p paths) string {
	return filepath.Join(filepath.Dir(p.itemIndex), "icon-cache")
}

// ensureIconStore 按当前客户端建 NPK 解码缓存。
func (s *server) ensureIconStore() {
	s.artMu.Lock()
	defer s.artMu.Unlock()
	if s.icons != nil || s.paths.clientPVF == "" {
		return
	}
	dir := filepath.Join(filepath.Dir(s.paths.clientPVF), "ImagePacks2")
	s.icons = &iconStore{cache: npkicon.NewCache(dir)}
}

// iconPNG 按物品 ID 取图标 PNG 字节：先查落盘缓存，再解 NPK，最后写缓存。
func (s *server) iconPNG(id int64) ([]byte, error) {
	if s.iconMap == nil {
		return nil, fmt.Errorf("图标映射表不可用，请先运行 -build-icon-map 生成")
	}
	iconPath, frame, ok := s.iconMap.iconOf(id)
	if !ok {
		return nil, fmt.Errorf("物品 %d 没有图标映射", id)
	}
	cacheFile := filepath.Join(iconCacheDir(s.paths), strconv.FormatInt(id, 10)+".png")
	if raw, err := os.ReadFile(cacheFile); err == nil && len(raw) > 0 {
		return raw, nil
	}
	s.ensureIconStore()
	if s.icons == nil {
		return nil, fmt.Errorf("当前客户端缺少 ImagePacks2，无法解出图标")
	}
	raw, err := s.icons.cache.PNG(iconPath, frame)
	if err != nil {
		return nil, err
	}
	if err := os.MkdirAll(filepath.Dir(cacheFile), 0o755); err == nil {
		_ = os.WriteFile(cacheFile, raw, 0o644)
	}
	return raw, nil
}

// iconBase64 供前端 <img src="data:image/png;base64,...">直接使用。
func (s *server) iconBase64(id int64) (map[string]any, error) {
	raw, err := s.iconPNG(id)
	if err != nil {
		return nil, err
	}
	return map[string]any{
		"id":   id,
		"png":  base64.StdEncoding.EncodeToString(raw),
		"size": len(raw),
	}, nil
}

// firstInt 取字符串里第一个整数。
func firstInt(s string) (int, bool) {
	for _, f := range strings.Fields(s) {
		if n, err := strconv.Atoi(f); err == nil {
			return n, true
		}
	}
	return 0, false
}

// parseIconField 从物品定义文本里取 [icon] 的图集路径与帧号。
//
// 帧号的排版实测有两种，必须都认：
//
//	[icon]
//	`Item/stackable/consumption_2.img`
//	368
//
//	[icon]
//	`item/new_equipment/.../leather_pants.img` 121
func parseIconField(text string) (string, int, bool) {
	lines := strings.Split(text, "\n")
	for i := 0; i < len(lines); i++ {
		if strings.TrimSpace(lines[i]) != "[icon]" {
			continue
		}
		for j := i + 1; j < len(lines) && j <= i+4; j++ {
			line := strings.TrimSpace(lines[j])
			if line == "" {
				continue
			}
			a := strings.Index(line, "`")
			if a < 0 {
				break
			}
			b := strings.Index(line[a+1:], "`")
			if b < 0 {
				break
			}
			iconPath := strings.TrimSpace(line[a+1 : a+1+b])
			// 帧号可能就在反引号后面（同行），也可能在下一行。
			if n, ok := firstInt(line[a+1+b+1:]); ok {
				return iconPath, n, true
			}
			for k := j + 1; k < len(lines) && k <= j+4; k++ {
				next := strings.TrimSpace(lines[k])
				if next == "" {
					continue
				}
				if n, ok := firstInt(next); ok {
					return iconPath, n, true
				}
				break
			}
			return iconPath, 0, true
		}
	}
	return "", 0, false
}

// probeIconField 诊断单个物品的 [icon] 解析：打印我们解码出的原始文本邻域。
func probeIconField(p paths, id uint32, clientPVF string) error {
	if clientPVF == "" {
		clientPVF = p.clientPVF
	}
	idx, _, err := loadGMItemIndex(p, IndexOptions{Configs: p.configs, IndexPath: p.itemIndex})
	if err != nil {
		return err
	}
	it, ok := idx.Get(id)
	if !ok {
		return fmt.Errorf("物品库没有 %d", id)
	}
	arch, err := openGMArchive(clientPVF)
	if err != nil {
		return err
	}
	text, err := arch.ReadText(it.Path)
	if err != nil {
		return err
	}
	fmt.Printf("物品 %d path=%s 文本 %d 字节\n", id, it.Path, len(text))
	lines := strings.Split(text, "\n")
	for i := range lines {
		if strings.TrimSpace(lines[i]) != "[icon]" {
			continue
		}
		for j := i; j < len(lines) && j <= i+5; j++ {
			fmt.Printf("  [%d] %q\n", j, lines[j])
		}
		break
	}
	iconPath, frame, ok := parseIconField(text)
	fmt.Printf("parseIconField → path=%q frame=%d ok=%v\n", iconPath, frame, ok)
	if !ok {
		return fmt.Errorf("物品 %d 缺少图标定义", id)
	}
	// 同时检查真实资源帧，不能仅凭 PVF 中存在路径判定图标可用。
	cache := npkicon.NewCache(filepath.Join(filepath.Dir(clientPVF), "ImagePacks2"))
	raw, err := cache.PNG(iconPath, frame)
	if err != nil {
		return err
	}
	config, err := png.DecodeConfig(bytes.NewReader(raw))
	if err != nil {
		return err
	}
	fmt.Printf("图标解码成功：%d×%d，PNG %d 字节\n", config.Width, config.Height, len(raw))
	return nil
}

// topLevelSectionLines 返回 section 段的取值，但**只看顶层**：
// 嵌在 [if]/[then] 块里的同名字段一律不算。
//
// 为什么必须这样：条件效果块里会出现和装备属性同名的段，例如
//
//	[then]
//	[probability] 30
//	[equipment duration] 60000   ← 这是"触发后持续 60 秒"，不是装备期限
//	[appendage] 902
//	[/then]
//
// 按普通取法会把条件效果误当成基础属性，之前就把 60000 显示成了「装备期限」。
func topLevelSectionLines(text, section string) []string {
	lines := strings.Split(text, "\n")
	// 先识别成对区段，避免把战斗专用配置、条件块中的同名字段当作基础属性。
	paired := map[string]bool{}
	for _, line := range lines {
		tag := strings.TrimSpace(line)
		if strings.HasPrefix(tag, "[/") && strings.HasSuffix(tag, "]") {
			paired["["+tag[2:]] = true
		}
	}
	var stack []string
	for i := 0; i < len(lines); i++ {
		trimmed := strings.TrimSpace(lines[i])
		if !strings.HasPrefix(trimmed, "[") || !strings.HasSuffix(trimmed, "]") {
			continue
		}
		if strings.HasPrefix(trimmed, "[/") {
			if len(stack) > 0 && stack[len(stack)-1] == "["+trimmed[2:] {
				stack = stack[:len(stack)-1]
			}
			continue
		}
		// 老式套装以不闭合的标记切换后续属性作用域，不属于单件常态属性。
		if len(stack) == 0 && trimmed == "[set ability]" && !paired[trimmed] && section != trimmed {
			return nil
		}
		if len(stack) != 0 || trimmed != section {
			if paired[trimmed] {
				stack = append(stack, trimmed)
			}
			continue
		}
		out := []string{}
		for j := i + 1; j < len(lines); j++ {
			next := strings.TrimSpace(lines[j])
			if next == "" {
				continue
			}
			if strings.HasPrefix(next, "[") && strings.HasSuffix(next, "]") {
				break
			}
			out = append(out, next)
		}
		return out
	}
	return nil
}

// sectionTokens 取 section 段里全部反引号 token。
// [usable job] 可能一列就是好几个职业（`[swordman]` `[fighter]`），所以不能只取第一个。
func sectionTokens(text, section string) []string {
	var out []string
	for _, line := range sectionLines(text, section) {
		for {
			a := strings.Index(line, "`")
			if a < 0 {
				break
			}
			b := strings.Index(line[a+1:], "`")
			if b < 0 {
				break
			}
			out = append(out, strings.TrimSpace(line[a+1:a+1+b]))
			line = line[a+1+b+1:]
		}
	}
	return out
}

// sectionToken 取 section 段里第一个反引号 token（遇到下一个 [段] 就停）。
//
// 用途示例（装备定义实测）：
//
//	[equipment type]
//	`[coat]`
//	14
func sectionToken(text, section string) string {
	if tokens := sectionTokens(text, section); len(tokens) > 0 {
		return tokens[0]
	}
	return ""
}

// sectionInt 取 section 段里第一个整数，跳过反引号里的内容
// （[equipment type] 后面那个 14 是枚举值，不是等级，别混用）。
func sectionInt(text, section string) int {
	n, _ := sectionIntOK(text, section)
	return n
}

// sectionIntOK 同 sectionInt，但会告诉调用方"这一段到底存不存在"——
// 品质 0（普通）是合法值，不能拿 0 当"没有"。
func sectionIntOK(text, section string) (int, bool) {
	for _, line := range sectionLines(text, section) {
		trimmed := stripBackticks(line)
		if n, ok := firstInt(trimmed); ok {
			return n, true
		}
	}
	return 0, false
}

// sectionLines 返回 section 段之后、下一个 [段] 之前的非空行。
func sectionLines(text, section string) []string {
	lines := strings.Split(text, "\n")
	for i := 0; i < len(lines); i++ {
		if strings.TrimSpace(lines[i]) != section {
			continue
		}
		out := []string{}
		for j := i + 1; j < len(lines) && j <= i+5; j++ {
			trimmed := strings.TrimSpace(lines[j])
			if trimmed == "" {
				continue
			}
			if strings.HasPrefix(trimmed, "[") && strings.HasSuffix(trimmed, "]") {
				break
			}
			out = append(out, trimmed)
		}
		return out
	}
	return nil
}

func stripBackticks(line string) string {
	for {
		a := strings.Index(line, "`")
		if a < 0 {
			return line
		}
		b := strings.Index(line[a+1:], "`")
		if b < 0 {
			return line[:a]
		}
		line = line[:a] + " " + line[a+1+b+1:]
	}
}

// surveySections 扫描装备定义，统计出现过的段名与次数（诊断用，不连数据库）。
// 用途：详情卡的字段白名单必须来自真实数据，而不是照某一件装备猜。
func surveySections(p paths, clientPVF string, limit int) error {
	if clientPVF == "" {
		clientPVF = p.clientPVF
	}
	idx, _, err := loadGMItemIndex(p, IndexOptions{Configs: p.configs, IndexPath: p.itemIndex})
	if err != nil {
		return err
	}
	arch, err := openGMArchive(clientPVF)
	if err != nil {
		return err
	}
	counts := map[string]int{}
	samples := map[string]string{}
	scanned := 0
	previewWidths := map[string]int{}
	for _, field := range equipmentPresentationFields {
		width := 1
		if field.paired {
			width = 2
		}
		previewWidths[field.key] = width
		if field.add != "" {
			previewWidths[field.add] = width
		}
	}
	previewFields, previewMismatches := 0, 0
	var mismatchSamples []string
	awakeningSeen := map[string]bool{}
	awakeningErrors := 0
	fameCounts := map[string]int{}
	fameErrors := 0
	for _, it := range idx.items {
		if it.Kind != "equipment" || it.Path == "" {
			continue
		}
		text, err := arch.ReadText(it.Path)
		if err != nil {
			continue
		}
		scanned++
		fame, fameErr := resolveEquipmentFame(arch, text)
		if fameErr != nil {
			fameErrors++
			if len(mismatchSamples) < 20 {
				mismatchSamples = append(mismatchSamples, fmt.Sprintf("物品 %d：%v", it.ID, fameErr))
			}
		} else if fame.Base == nil {
			fameCounts["未标注"]++
		} else if strings.HasPrefix(fame.Source, "名望关联表") {
			fameCounts["关联表"]++
		} else {
			fameCounts["直接定义"]++
		}
		if reference := strings.Join(topLevelSectionLines(text, "[equipment awakening option]"), " "); reference != "" && !awakeningSeen[reference] {
			awakeningSeen[reference] = true
			if _, err := equipmentAwakeningSections(arch, text); err != nil {
				awakeningErrors++
				if len(mismatchSamples) < 20 {
					mismatchSamples = append(mismatchSamples, fmt.Sprintf("物品 %d：%v", it.ID, err))
				}
			}
		}
		for _, field := range equipmentPreviewOperations(text) {
			width, known := previewWidths[field.key]
			if !known {
				continue
			}
			previewFields++
			values, valid := equipmentPreviewValues(field.value)
			if !valid || len(values) == 0 || len(values) > width {
				previewMismatches++
				if len(mismatchSamples) < 20 {
					mismatchSamples = append(mismatchSamples, fmt.Sprintf("物品 %d %s = %s", it.ID, field.key, field.value))
				}
			}
		}
		for _, line := range strings.Split(text, "\n") {
			trimmed := strings.TrimSpace(line)
			if len(trimmed) < 3 || !strings.HasPrefix(trimmed, "[") || !strings.HasSuffix(trimmed, "]") {
				continue
			}
			name := trimmed
			counts[name]++
			if _, ok := samples[name]; !ok {
				if v := strings.Join(sectionLines(text, name), " / "); v != "" {
					if len(v) > 60 {
						v = v[:60]
					}
					samples[name] = v
				}
			}
		}
	}
	type kv struct {
		name  string
		count int
	}
	list := make([]kv, 0, len(counts))
	for name, count := range counts {
		list = append(list, kv{name, count})
	}
	sort.Slice(list, func(i, j int) bool {
		if list[i].count != list[j].count {
			return list[i].count > list[j].count
		}
		return list[i].name < list[j].name
	})
	fmt.Printf("扫描装备 %d 件，出现过的段名共 %d 个；按出现次数列出前 %d 个：\n", scanned, len(list), limit)
	fmt.Printf("统一属性预览：核对 %d 个顶层字段，格式不匹配 %d 个\n", previewFields, previewMismatches)
	fmt.Printf("装备觉醒属性：引用 %d 张表，解析失败 %d 张\n", len(awakeningSeen), awakeningErrors)
	fmt.Printf("装备基础名望：直接定义 %d 件，关联表 %d 件，未标注 %d 件，解析异常 %d 件\n", fameCounts["直接定义"], fameCounts["关联表"], fameCounts["未标注"], fameErrors)
	for _, sample := range mismatchSamples {
		fmt.Printf("  待核对：%s\n", sample)
	}
	for i, item := range list {
		if i >= limit {
			break
		}
		fmt.Printf("  %-42s %7d   例：%s\n", item.name, item.count, samples[item.name])
	}
	return nil
}

// surveyEffectKeys 统计装备效果里用到的词条 key 与出现次数（诊断用，不连数据库）。
// 用途：先看清规模，再决定要不要人工维护一份中文对照。
func surveyEffectKeys(p paths, clientPVF string, limit int) error {
	if clientPVF == "" {
		clientPVF = p.clientPVF
	}
	idx, _, err := loadGMItemIndex(p, IndexOptions{Configs: p.configs, IndexPath: p.itemIndex})
	if err != nil {
		return err
	}
	arch, err := openGMArchive(clientPVF)
	if err != nil {
		return err
	}
	counts := map[string]int{}
	scanned := 0
	for _, it := range idx.items {
		if it.Kind != "equipment" || it.Path == "" {
			continue
		}
		text, err := arch.ReadText(it.Path)
		if err != nil {
			continue
		}
		scanned++
		for _, section := range effectSections {
			for _, line := range sectionLines(text, section) {
				tokens := lineTokens(line)
				if len(tokens) == 0 || lastNumber(line) == "" {
					continue
				}
				counts[tokens[0]]++
			}
		}
	}
	type kv struct {
		key   string
		count int
	}
	list := make([]kv, 0, len(counts))
	for k, c := range counts {
		list = append(list, kv{k, c})
	}
	sort.Slice(list, func(i, j int) bool {
		if list[i].count != list[j].count {
			return list[i].count > list[j].count
		}
		return list[i].key < list[j].key
	})
	fmt.Printf("扫描装备 %d 件，效果词条共 %d 个不同 key；前 %d 个：\n", scanned, len(list), limit)
	for i, item := range list {
		if i >= limit {
			break
		}
		fmt.Printf("  %-46s %7d\n", item.key, item.count)
	}
	return nil
}

// surveyConditionSections 统计 [if]/[then] 条件块里出现过的段名与次数（诊断用，不连数据库）。
// 用途：条件/效果里的段名和顶层那批完全不同，标签表必须按实测补，不能照顶层的猜。
func surveyConditionSections(p paths, clientPVF string, limit int) error {
	if clientPVF == "" {
		clientPVF = p.clientPVF
	}
	idx, _, err := loadGMItemIndex(p, IndexOptions{Configs: p.configs, IndexPath: p.itemIndex})
	if err != nil {
		return err
	}
	arch, err := openGMArchive(clientPVF)
	if err != nil {
		return err
	}
	counts := map[string]int{}
	samples := map[string]string{}
	scanned := 0
	for _, it := range idx.items {
		if it.Kind != "equipment" || it.Path == "" {
			continue
		}
		text, err := arch.ReadText(it.Path)
		if err != nil {
			continue
		}
		scanned++
		depth := 0
		for _, raw := range strings.Split(text, "\n") {
			t := strings.TrimSpace(raw)
			switch t {
			case "[if]", "[then]":
				depth++
				continue
			case "[/if]", "[/then]":
				if depth > 0 {
					depth--
				}
				continue
			}
			if depth == 0 || !strings.HasPrefix(t, "[") || !strings.HasSuffix(t, "]") || strings.HasPrefix(t, "[/") {
				continue
			}
			counts[t]++
			if _, ok := samples[t]; !ok {
				if v := strings.Join(sectionLines(text, t), " / "); v != "" {
					if len(v) > 40 {
						v = v[:40]
					}
					samples[t] = v
				}
			}
		}
	}
	type kv struct {
		name  string
		count int
	}
	list := make([]kv, 0, len(counts))
	for name, count := range counts {
		list = append(list, kv{name, count})
	}
	sort.Slice(list, func(i, j int) bool {
		if list[i].count != list[j].count {
			return list[i].count > list[j].count
		}
		return list[i].name < list[j].name
	})
	fmt.Printf("扫描装备 %d 件，条件块里出现过的段名共 %d 个；前 %d 个：\n", scanned, len(list), limit)
	for i, item := range list {
		if i >= limit {
			break
		}
		fmt.Printf("  %-42s %7d   例：%s\n", item.name, item.count, samples[item.name])
	}
	return nil
}

// probeNPKSearch 在 ImagePacks2 全量 NPK 里按条目名子串搜索（诊断用，不连数据库）。
// 用途：确认某个贴图条目到底存在于哪个包，避免"在那个包里没找到"这种误判。
func probeNPKSearch(imagePacksDir, needle string, limit int) error {
	lower := strings.ToLower(needle)
	files, err := filepath.Glob(filepath.Join(imagePacksDir, "*.NPK"))
	if err != nil || len(files) == 0 {
		files, _ = filepath.Glob(filepath.Join(imagePacksDir, "*.npk"))
	}
	fmt.Printf("在 %d 个 NPK 中搜索 %q …\n", len(files), needle)
	total, pkgs := 0, 0
	for _, path := range files {
		arch, err := npkicon.OpenArchive(path)
		if err != nil {
			continue
		}
		hits := 0
		for _, name := range arch.Names() {
			if strings.Contains(strings.ToLower(name), lower) {
				hits++
				if total < limit {
					fmt.Printf("  %s  →  %s\n", filepath.Base(path), name)
				}
			}
		}
		if hits > 0 {
			pkgs++
			total += hits
		}
	}
	fmt.Printf("命中 %d 条，分布在 %d 个包里\n", total, pkgs)
	return nil
}

// probeNPK 列出某个 NPK 的条目并解出若干帧为 PNG（诊断用，不连数据库）。
// 用途：验证角色立绘/时装贴图这条解码链（与图标同一条路径）能不能跑通。
func probeNPK(npkPath, match, outDir string, frames, limit int) error {
	arch, err := npkicon.OpenArchive(npkPath)
	if err != nil {
		return err
	}
	names := arch.Names()
	sort.Strings(names)
	fmt.Printf("%s：%d 个条目\n", filepath.Base(npkPath), len(names))
	lower := strings.ToLower(match)
	picked := []string{}
	for _, n := range names {
		if lower == "" || strings.Contains(strings.ToLower(n), lower) {
			if len(picked) < limit {
				picked = append(picked, n)
			}
		}
	}
	if len(picked) == 0 {
		fmt.Printf("  没有匹配 %q 的条目；样例：\n", match)
		for i, n := range names {
			if i >= 8 {
				break
			}
			fmt.Printf("    %s\n", n)
		}
		return nil
	}
	// 先 dump 第一项的头部字节，便于对照 IMG 版本/结构差异
	if raw, ok := arch.Read(picked[0]); ok {
		// 落一份原始字节，便于用外部工具按字节试错（IMG 新版本的字段排布）
		rawFile := filepath.Join(outDir, "raw_"+filepath.Base(picked[0]))
		if err := os.WriteFile(rawFile, raw, 0o644); err != nil {
			return err
		}
		fmt.Printf("  原始字节已写出：%s（%d 字节）\n", rawFile, len(raw))
		n := len(raw)
		if n > 96 {
			n = 96
		}
		fmt.Printf("  %s 头部（共 %d 字节）：\n", picked[0], len(raw))
		for i := 0; i < n; i += 16 {
			end := i + 16
			if end > n {
				end = n
			}
			row := raw[i:end]
			hexs := make([]string, 0, len(row))
			text := make([]byte, 0, len(row))
			for _, b := range row {
				hexs = append(hexs, fmt.Sprintf("%02X", b))
				if b >= 32 && b < 127 {
					text = append(text, b)
				} else {
					text = append(text, '.')
				}
			}
			fmt.Printf("    %04X  %-47s |%s|\n", i, strings.Join(hexs, " "), string(text))
		}
	}
	cache := npkicon.NewCache(filepath.Dir(npkPath))
	for _, name := range picked {
		raw, ok := arch.Read(name)
		if !ok {
			fmt.Printf("  %s：读取失败\n", name)
			continue
		}
		if frames <= 0 {
			frames = 1
		}
		for f := 0; f < frames; f++ {
			im, err := npkicon.DecodeFrame(raw, f)
			if err != nil {
				fmt.Printf("  %s 第 %d 帧：%v\n", name, f, err)
				break
			}
			b := im.Bounds()
			file := filepath.Join(outDir, fmt.Sprintf("probe_%d_%d.png", len(picked), f))
			fh, err := os.Create(file)
			if err != nil {
				return err
			}
			if err := png.Encode(fh, im); err != nil {
				fh.Close()
				return err
			}
			fh.Close()
			fmt.Printf("  %s 第 %d 帧：%dx%d → %s\n", name, f, b.Dx(), b.Dy(), file)
		}
	}
	_ = cache
	return nil
}

// probePaths 按子串搜索内层 PVF 的文件路径（诊断用，不连数据库）。
// 用途：找角色立绘/时装贴图/.ani 动画这类资源到底放在哪个目录、怎么命名。
func probePaths(p paths, clientPVF, needle string, limit int) error {
	if clientPVF == "" {
		clientPVF = p.clientPVF
	}
	arch, err := openGMArchive(clientPVF)
	if err != nil {
		return err
	}
	if text, err := arch.ReadText(needle); err == nil {
		fmt.Println(text)
		return nil
	}
	lower := strings.ToLower(needle)
	dirs := map[string]int{}
	hits := []string{}
	for f := range arch.AllFiles() {
		path := strings.ToLower(strings.ReplaceAll(f.ArchivePath, "\\", "/"))
		if !strings.Contains(path, lower) {
			continue
		}
		if i := strings.LastIndex(path, "/"); i > 0 {
			dirs[path[:i]]++
		}
		if len(hits) < limit {
			hits = append(hits, f.ArchivePath)
		}
	}
	fmt.Printf("含 %q 的文件（样例最多 %d 条）：\n", needle, limit)
	for _, h := range hits {
		fmt.Printf("  %s\n", h)
		if strings.EqualFold(strings.ReplaceAll(h, "\\", "/"), lower) {
			text, err := arch.ReadText(h)
			if err != nil {
				return err
			}
			fmt.Println(text)
		}
	}
	type kv struct {
		dir string
		n   int
	}
	list := make([]kv, 0, len(dirs))
	for d, n := range dirs {
		list = append(list, kv{d, n})
	}
	sort.Slice(list, func(i, j int) bool {
		if list[i].n != list[j].n {
			return list[i].n > list[j].n
		}
		return list[i].dir < list[j].dir
	})
	fmt.Printf("目录分布（共 %d 个目录，按文件数排前 25）：\n", len(list))
	for i, item := range list {
		if i >= 25 {
			break
		}
		fmt.Printf("  %-64s %6d\n", item.dir, item.n)
	}
	return nil
}

// probeContent 在客户端 PVF 的脚本文本里按子串搜索（诊断用，不连数据库）。
// 用途：确认觉醒立绘 .ani 被哪份技能/角色脚本引用，避免按文件名猜归属。
func probeContent(p paths, clientPVF, needle string, limit int) error {
	if clientPVF == "" {
		clientPVF = p.clientPVF
	}
	arch, err := openGMArchive(clientPVF)
	if err != nil {
		return err
	}
	lower := strings.ToLower(needle)
	textExt := map[string]bool{
		".skl": true, ".chr": true, ".ani": true, ".als": true, ".act": true,
		".lst": true, ".etc": true, ".cos": true, ".ai": true, ".map": true,
		".stk": true, ".equ": true,
	}
	scanned, hits := 0, 0
	for f := range arch.AllFiles() {
		if hits >= limit {
			break
		}
		if !textExt[strings.ToLower(filepath.Ext(f.Name))] || f.Size > 4<<20 {
			continue
		}
		text, err := arch.ReadText(f.ArchivePath)
		if err != nil {
			continue
		}
		scanned++
		if !strings.Contains(strings.ToLower(text), lower) {
			continue
		}
		hits++
		fmt.Printf("%s\n", f.ArchivePath)
		shown := 0
		for _, line := range strings.Split(text, "\n") {
			if strings.Contains(strings.ToLower(line), lower) {
				fmt.Printf("    %s\n", strings.TrimSpace(line))
				shown++
				if shown >= 3 {
					break
				}
			}
		}
	}
	fmt.Printf("扫描 %d 个脚本，命中 %d 个（上限 %d）。\n", scanned, hits, limit)
	return nil
}

// probeTables 列出内层 PVF 里所有字符串表（诊断用，不连数据库）。
// 用途：确认装着"装备效果词条名"的表到底在不在我读的那 11 张里。
func probeTables(p paths, clientPVF string) error {
	if clientPVF == "" {
		clientPVF = p.clientPVF
	}
	arch, err := openGMArchive(clientPVF)
	if err != nil {
		return err
	}
	fmt.Printf("归档共 %d 个文件；其中 string/ 下的文本表：\n", arch.FileCount())
	known := map[string]bool{}
	for _, t := range clientNameTables {
		known[strings.ToLower(t)] = true
	}
	found := 0
	sample := []string{}
	for f := range arch.AllFiles() {
		path := strings.ToLower(strings.ReplaceAll(f.Path, "\\", "/"))
		if !strings.HasSuffix(path, ".uv.str") {
			if len(sample) < 8 {
				sample = append(sample, f.Path)
			}
			continue
		}
		mark := "  "
		if known[path] {
			mark = "* " // * = 当前已经在读的表
		}
		fmt.Printf("  %s%-46s %8d 字节\n", mark, f.Path, f.Size)
		found++
	}
	if found == 0 {
		// 路径格式可能与预期不同，先看清真实写法再判断。
		fmt.Printf("  没找到 .uv.str；归档里的路径样例：\n")
		for _, s := range sample {
			fmt.Printf("    %s\n", s)
		}
	}
	fmt.Printf("共 %d 张；带 * 的是当前读取的 %d 张\n", found, len(clientNameTables))
	return nil
}

// probeStrings 在客户端字符串表里按子串搜 key（诊断用，不连数据库）。
// 用途：确认装备效果里的词条名（如 skill attack bonus rate）在表里到底写成什么。
func probeStrings(p paths, clientPVF, needle string, limit int) error {
	if clientPVF == "" {
		clientPVF = p.clientPVF
	}
	arch, err := openGMArchive(clientPVF)
	if err != nil {
		return err
	}
	lower := strings.ToLower(needle)
	hitKey := readStringsFrom(arch, func(key string) bool {
		return strings.Contains(strings.ToLower(key), lower)
	})
	fmt.Printf("key 命中 %d 条：\n", len(hitKey))
	shown := 0
	for key, value := range hitKey {
		if shown >= limit {
			break
		}
		fmt.Printf("  %-46s = %s\n", key, value)
		shown++
	}
	// 再按"值里包含子串"搜一遍：词条名有可能被写在别的键上。
	hitValue := []string{}
	if len(hitKey) == 0 || shown < limit {
		all := readStringsFrom(arch, func(string) bool { return true })
		for key, value := range all {
			if strings.Contains(strings.ToLower(value), lower) {
				hitValue = append(hitValue, key+" = "+value)
			}
		}
		sort.Strings(hitValue)
		fmt.Printf("value 命中 %d 条（前 %d）：\n", len(hitValue), limit)
		for i, line := range hitValue {
			if i >= limit {
				break
			}
			fmt.Printf("  %s\n", line)
		}
	}
	return nil
}

// probeItemDetail 打印悬停详情卡的组装结果（诊断用，不连数据库）。
// 用最小的 server 实例调用真正的组装函数，并**按真实启动那样加载名字/部位/职业/品质表**，
// 否则物品名会退化成资源路径、品质为空，验出来的东西不代表线上。
func probeItemDetail(p paths, id uint32) error {
	idx, _, err := loadGMItemIndex(p, IndexOptions{
		Configs:     p.configs,
		IndexPath:   p.itemIndex,
		SlotMap:     loadSlotMap(p.equipmentSlots),
		JobsMap:     loadJobsMap(p.equipmentJobs),
		RarityMap:   loadRarityMap(p.itemRarity),
		NamesClient: loadNames(p.namesClient),
	})
	if err != nil {
		return err
	}
	s := &server{paths: p, index: idx, detailMap: loadDetailMap(p.itemDetail), itemTexts: loadItemTextStore(p.itemText)}
	out, err := s.bridgeItemDetail(id)
	if err != nil {
		return err
	}
	payload, _ := json.MarshalIndent(out, "", "  ")
	fmt.Printf("%s\n", payload)
	debug.FreeOSMemory()
	var memory runtime.MemStats
	runtime.ReadMemStats(&memory)
	fmt.Fprintf(os.Stderr, "目录与详情保留后的堆内存：%.1f MiB\n", float64(memory.HeapAlloc)/(1<<20))
	runtime.KeepAlive(s)
	return nil
}

// probeItemDef 打印一件物品定义的全文（诊断用，不连数据库）。
func probeItemDef(p paths, id uint32, clientPVF string) error {
	if clientPVF == "" {
		clientPVF = p.clientPVF
	}
	idx, _, err := loadGMItemIndex(p, IndexOptions{Configs: p.configs, IndexPath: p.itemIndex})
	if err != nil {
		return err
	}
	it, ok := idx.Get(id)
	if !ok {
		return fmt.Errorf("物品库没有 %d", id)
	}
	arch, err := openGMArchive(clientPVF)
	if err != nil {
		return err
	}
	if tokens, tokenErr := arch.Tokens(it.Path); tokenErr == nil {
		limit := len(tokens)
		if limit > 8 {
			limit = 8
		}
		raw, _ := json.Marshal(tokens[:limit])
		fmt.Printf("开头原始字段：%s\n", raw)
	}
	text, err := arch.ReadText(it.Path)
	if err != nil {
		return err
	}
	fmt.Printf("物品 %d %s\n路径 %s（%d 字节）\n=== 定义全文 ===\n%s\n", id, it.Name, it.Path, len(text), text)
	return nil
}

// buildSlotMapFiles 遍历内层 PVF 的每件装备，导出完整部位表与职业限制表。
//
// 为什么需要：
//   - 部位：configs/equipment.slots.json 原本只有现役装备目录覆盖到的 3174 件，
//     其余 9.9 万件全落进「其它装备」，左侧分类树因此被一个大桶压过。
//   - 职业：索引里根本没填 Jobs，按职业筛永远返回 0 件。
//
// 两样都写在每件装备自己的定义里（[equipment type] / [usable job]），一趟遍历全拿到。
func buildSlotMapFiles(p paths, clientPVF, out, jobsOut, rarityOut, detailOut string) error {
	if clientPVF == "" {
		clientPVF = p.clientPVF
	}
	started := time.Now()
	idx, _, err := loadGMItemIndex(p, IndexOptions{Configs: p.configs, IndexPath: p.itemIndex})
	if err != nil {
		return fmt.Errorf("载入物品库失败：%w", err)
	}
	arch, err := openGMArchive(clientPVF)
	if err != nil {
		return fmt.Errorf("打开内层 PVF 失败：%w", err)
	}
	existing := loadSlotMap(out)
	slots := map[string]slotMapEntry{}
	jobs := map[string][]string{}
	rarity := map[string]int32{}
	details := map[string]string{}
	// 装备效果里的词条名（`skill attack bonus rate` 这类）要去客户端字符串表查中文。
	// 复用同一个归档读，不再开一份 760MB 的 PVF；查不到的键原样显示，不编造译文。
	statLabels := readStringsFrom(arch, func(string) bool { return true })
	fmt.Printf("客户端字符串表载入 %d 条（供装备效果取中文词条名）\n", len(statLabels))
	// appendage_<N> 的小表（几百条）：触发效果里 [appendage] N 引用的是它。
	appendageTexts := loadAppendageTexts(filepath.Join(filepath.Dir(p.itemText), "item.appendage.json"))
	fmt.Printf("appendage 文本载入 %d 条\n", len(appendageTexts))
	equipment, read, noCell, limited, unrestricted, noRarity := 0, 0, 0, 0, 0, 0
	// 下面这些是"没取到品质"的分类计数：不能只报一个总数，
	// 否则又会出现"以为覆盖全了、其实漏了一大块"的情况。
	pathless, readFailed := 0, 0
	noRarityKinds := map[string]int{}
	noRaritySamples := []string{}
	readFailedSamples := []string{}
	cells := map[string]int{}
	for n, it := range idx.items {
		if it.Path == "" {
			pathless++
			continue
		}
		text, err := arch.ReadText(it.Path)
		if err != nil {
			readFailed++
			if len(readFailedSamples) < 5 {
				readFailedSamples = append(readFailedSamples, fmt.Sprintf("%s(%s)", it.Path, it.Kind))
			}
			continue
		}
		// 品质对所有物品都取（装备/消耗品/材料都有 [rarity]），
		// 这是唯一能让品质筛选和品质配色对 10 万级物品都成立的来源。
		if value, ok := sectionIntOK(text, "[rarity]"); ok {
			rarity[strconv.FormatUint(uint64(it.ID), 10)] = int32(value)
		} else {
			noRarity++
			noRarityKinds[it.Kind]++
			if len(noRaritySamples) < 5 {
				noRaritySamples = append(noRaritySamples, fmt.Sprintf("%s(%s)", it.Path, it.Kind))
			}
		}
		if it.Kind != "equipment" {
			continue
		}
		equipment++
		read++
		// 职业限制：[usable job] 里只要出现 [all]（或整段为空）就视为通用，不入表。
		usable := sectionTokens(text, "[usable job]")
		generic := len(usable) == 0
		for _, u := range usable {
			if u == "[all]" {
				generic = true
				break
			}
		}
		if generic {
			unrestricted++
		} else {
			jobs[strconv.FormatUint(uint64(it.ID), 10)] = usable
			limited++
		}
		cell := sectionToken(text, "[equipment type]")
		if cell == "" {
			noCell++
			continue
		}
		cells[cell]++
		slots[strconv.FormatUint(uint64(it.ID), 10)] = slotMapEntry{Cell: cell, Level: int32(sectionInt(text, "[minimum level]"))}
		// 装备参数：按 detailExportFields 的顺序位置化存成 "值|值|…"，尾部空值裁掉，
		// 只为悬停详情卡服务（装备目录那份只覆盖 3174 件，不够用）。
		values := make([]string, len(detailExportFields))
		nonEmpty := 0
		for i, field := range detailExportFields {
			if field.label == "装备效果" {
				if effects := formatEffects(text, statLabels); len(effects) > 0 {
					// 多值字段内部用换行分隔：| 是字段分隔符，混用会让读取时整体错位
					values[i] = strings.Join(effects, "\n")
					nonEmpty = i + 1
				}
				continue
			}
			if field.label == "技能加成" {
				if rows := formatSkillDataUp(text); len(rows) > 0 {
					values[i] = strings.Join(rows, "\n")
					nonEmpty = i + 1
				}
				continue
			}
			if field.label == "触发效果" {
				if rows := formatConditionalEffects(text, statLabels, appendageTexts); len(rows) > 0 {
					values[i] = strings.Join(rows, "\n")
					nonEmpty = i + 1
				}
				continue
			}
			if field.key == "[equipment type]" {
				values[i] = cell
				nonEmpty = i + 1
				continue
			}
			v := strings.Join(topLevelSectionLines(text, field.key), " / ")
			if strings.Contains(v, "`") {
				v = sectionToken(text, field.key) // [attach type] 这类是反引号 token，取里面那截
			}
			if v != "" {
				values[i] = v
				nonEmpty = i + 1
			}
		}
		if nonEmpty > 0 {
			details[strconv.FormatUint(uint64(it.ID), 10)] = strings.Join(values[:nonEmpty], "|")
		}
		if (n+1)%50000 == 0 {
			fmt.Printf("  已处理 %d/%d，部位 %d、职业限制 %d、品质 %d，用时 %s\n", n+1, len(idx.items), len(slots), len(jobs), len(rarity), time.Since(started).Round(time.Second))
		}
	}
	// 把"没取到品质"的去向全部交代清楚：无路径 / 读取失败 / 定义里没有 [rarity]。
	fmt.Printf("品质覆盖交代：索引 %d 件 → 取到 %d；无路径 %d、读取失败 %d、定义无 [rarity] 段 %d\n",
		len(idx.items), len(rarity), pathless, readFailed, noRarity)
	if len(noRarityKinds) > 0 {
		parts := make([]string, 0, len(noRarityKinds))
		for kind, count := range noRarityKinds {
			parts = append(parts, fmt.Sprintf("%s=%d", kind, count))
		}
		sort.Strings(parts)
		fmt.Printf("  无 [rarity] 段的按 kind 分布：%s\n", strings.Join(parts, " "))
	}
	for _, s := range noRaritySamples {
		fmt.Printf("  无 [rarity] 段样例：%s\n", s)
	}
	for _, s := range readFailedSamples {
		fmt.Printf("  读取失败样例：%s\n", s)
	}
	kept := 0
	for k, v := range existing {
		if _, ok := slots[k]; !ok {
			slots[k] = v
			kept++
		}
	}
	file := slotMapFile{
		Source:  fmt.Sprintf("%s [equipment type] 全量导出（装备 %d 件，读到 %d，无部位 %d；保留原目录条目 %d）", filepath.Base(clientPVF), equipment, read, noCell, kept),
		BuiltAt: time.Now().Format(time.RFC3339),
		Slots:   slots,
	}
	raw, err := json.Marshal(file)
	if err != nil {
		return err
	}
	if err := os.MkdirAll(filepath.Dir(out), 0o755); err != nil {
		return err
	}
	if err := os.WriteFile(out, raw, 0o644); err != nil {
		return err
	}
	fmt.Printf("部位表已写出：%s\n  装备 %d 件 → 有部位 %d 件（保留原条目 %d）；部位种类 %d；文件 %.2f MB；用时 %s\n",
		out, equipment, len(slots), kept, len(cells), float64(len(raw))/1024/1024, time.Since(started).Round(time.Second))
	if jobsOut != "" {
		jobsFile := jobsMapFile{
			Source:  fmt.Sprintf("%s [usable job] 全量导出（装备 %d 件；有职业限制 %d，通用 %d）", filepath.Base(clientPVF), equipment, limited, unrestricted),
			BuiltAt: time.Now().Format(time.RFC3339),
			All:     unrestricted,
			Jobs:    jobs,
		}
		jobsRaw, err := json.Marshal(jobsFile)
		if err != nil {
			return err
		}
		if err := os.WriteFile(jobsOut, jobsRaw, 0o644); err != nil {
			return err
		}
		fmt.Printf("职业表已写出：%s\n  有职业限制 %d 件，通用 %d 件；文件 %.2f MB\n",
			jobsOut, limited, unrestricted, float64(len(jobsRaw))/1024/1024)
	}
	if rarityOut != "" {
		rarityFile := rarityMapFile{
			Source:  fmt.Sprintf("%s [rarity] 全量导出（物品 %d 件，取到品质 %d，无该段 %d）", filepath.Base(clientPVF), len(idx.items), len(rarity), noRarity),
			BuiltAt: time.Now().Format(time.RFC3339),
			Rarity:  rarity,
		}
		rarityRaw, err := json.Marshal(rarityFile)
		if err != nil {
			return err
		}
		if err := os.WriteFile(rarityOut, rarityRaw, 0o644); err != nil {
			return err
		}
		fmt.Printf("品质表已写出：%s\n  取到品质 %d 件，无 [rarity] 段 %d 件；文件 %.2f MB\n",
			rarityOut, len(rarity), noRarity, float64(len(rarityRaw))/1024/1024)
	}
	if detailOut != "" {
		labels := make([]string, len(detailExportFields))
		for i, field := range detailExportFields {
			labels[i] = field.label
		}
		detailFile := detailMapFile{
			Source:  fmt.Sprintf("%s 装备参数导出（装备 %d 件，有参数 %d 件）", filepath.Base(clientPVF), equipment, len(details)),
			BuiltAt: time.Now().Format(time.RFC3339),
			Fields:  labels,
			Items:   details,
		}
		detailRaw, err := json.Marshal(detailFile)
		if err != nil {
			return err
		}
		if err := os.WriteFile(detailOut, detailRaw, 0o644); err != nil {
			return err
		}
		fmt.Printf("详情表已写出：%s\n  有参数 %d 件 / 装备 %d 件；字段 %d 个；文件 %.2f MB\n",
			detailOut, len(details), equipment, len(labels), float64(len(detailRaw))/1024/1024)
	}
	return nil
}

// buildIconMapFiles 离线生成"物品 → 图标"映射表。
//
// 只写一张几 MB 的紧凑表，不导出任何图片；图标由运行时按需解、按需缓存。
func buildIconMapFiles(p paths, clientPVF, out string) error {
	if clientPVF == "" {
		clientPVF = p.clientPVF
	}
	started := time.Now()
	fmt.Printf("读取物品库：%s\n", p.itemIndex)
	idx, _, err := loadGMItemIndex(p, IndexOptions{Configs: p.configs, IndexPath: p.itemIndex})
	if err != nil {
		return fmt.Errorf("载入物品库失败：%w", err)
	}
	items := idx.items
	fmt.Printf("物品 %d 件；打开内层 PVF：%s\n", len(items), clientPVF)

	arch, err := openGMArchive(clientPVF)
	if err != nil {
		return fmt.Errorf("打开内层 PVF 失败：%w", err)
	}

	imageIndex := map[string]int64{}
	var images []string
	var triples []int64
	missing, parsed := 0, 0
	shownErr, shownParse := 0, 0
	for n, it := range items {
		if it.Path == "" {
			missing++
			continue
		}
		// 注意：PVF 里的脚本是分词编码存的，必须用 ReadText 解码成脚本文本，
		// ReadRaw 拿到的是原始字节，看不到 [icon] 段。
		text, err := arch.ReadText(it.Path)
		if err != nil {
			missing++
			if shownErr < 3 {
				fmt.Printf("  读取失败 %q：%v\n", it.Path, err)
				shownErr++
			}
			continue
		}
		iconPath, frame, ok := parseIconField(text)
		if !ok || iconPath == "" {
			missing++
			if shownParse < 3 {
				head := text
				if len(head) > 160 {
					head = head[:160]
				}
				fmt.Printf("  无 [icon] %q（%d 字节）：%q\n", it.Path, len(text), head)
				shownParse++
			}
			continue
		}
		key := npkicon.Normalize(iconPath)
		slot, ok := imageIndex[key]
		if !ok {
			slot = int64(len(images))
			imageIndex[key] = slot
			images = append(images, key)
		}
		triples = append(triples, int64(it.ID), slot, int64(frame))
		parsed++
		if (n+1)%50000 == 0 {
			fmt.Printf("  已处理 %d/%d，命中 %d，用时 %s\n", n+1, len(items), parsed, time.Since(started).Round(time.Second))
		}
	}
	// 按物品 ID 升序重排三元组。注意 sort.Slice 传的是元素下标（0..len-1），
	// 而这里是三元组流，必须先排组下标再摊平，不能直接拿下标乘 3。
	groups := len(triples) / 3
	order := make([]int, groups)
	for i := range order {
		order[i] = i
	}
	sort.Slice(order, func(a, b int) bool {
		return triples[order[a]*3] < triples[order[b]*3]
	})
	flat := make([]int64, 0, len(triples))
	for _, i := range order {
		flat = append(flat, triples[i*3], triples[i*3+1], triples[i*3+2])
	}
	triples = flat

	out2 := struct {
		ImagePacks2 string   `json:"image_packs2"`
		Images      []string `json:"images"`
		Items       []int64  `json:"items"`
	}{
		ImagePacks2: filepath.Join(filepath.Dir(clientPVF), "ImagePacks2"),
		Images:      images,
		Items:       triples,
	}
	if err := os.MkdirAll(filepath.Dir(out), 0o755); err != nil {
		return err
	}
	var buf bytes.Buffer
	enc := json.NewEncoder(&buf)
	enc.SetEscapeHTML(false)
	if err := enc.Encode(&out2); err != nil {
		return err
	}
	if err := os.WriteFile(out, buf.Bytes(), 0o644); err != nil {
		return err
	}
	fmt.Printf("映射表已写出：%s\n  物品 %d 件命中图标，未命中 %d；图集 %d 张；文件 %.1f MB；总用时 %s\n",
		out, parsed, missing, len(images), float64(buf.Len())/1024/1024, time.Since(started).Round(time.Second))
	return nil
}
