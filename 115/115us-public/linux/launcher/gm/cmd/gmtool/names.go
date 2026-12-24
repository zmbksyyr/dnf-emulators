// 本文件解决两个"数据来源"问题，都只在离线构建时跑一次（-build-data）：
//
//  1. 物品显示名：客户端内层 PVF 里的文本表才是游戏真正显示的文本。
//     runtime/l10n/names.zh.json 是另一条流水线（work-cn/tools/rewrite_str.py）
//     的中间产物：它的物品名来自 90 版中文客户端词典 + 术语逐词对照 + 机器翻译，
//     而客户端真正加载的是内层 PVF 里的 string/*.uv.str 文本表。两者会不一致，例如
//     name_101001153：names.zh.json =「原始的星辰 - 短剑」，客户端 =「太初之星 - 短剑」。
//     所以这里从客户端内层 PVF 的文本表导出 names.client.json，作为 GM 工具的第一名字来源，
//     并且不覆盖 runtime/l10n/names.zh.json（那条流水线还在用）。
//
//  2. 装备部位/等级：items.index.json 只带 id/name/kind/grade/rarity，没有
//     [equipment type] 与 [minimum level]。这里把装备目录里这两列抽成一张紧凑的
//     id -> [部位cell, 最低等级] 表（equipment.slots.json），供筛选使用。
//
// 证据（2026-09 本机实测）：
//   - 客户端内层 PVF：D:\115us\work-cn\verify\clientpatch\Script.inner.pvf
//     （format=dfo_20260901_inner，5,650,173 文件 / 82,571 组）
//   - string/equipment.uv.str 里含 "name_101001153>太初之星 - 短剑"（游戏里显示的名字）
//   - string/ui.uv.str 里含 common_rarity_0..8 = 普通/高级/稀有/神器/史诗/勇者/传说/神话/太初
//   - 2026-09-24 复核：当前中文表存在空白及“测试”占位，不能据键存在认定名称正确。
//     道具名称改由原始 [name] 引用及中韩对照目录覆盖，补译保留来源和原文。
package main

import (
	"bufio"
	"bytes"
	"dfolauncher/gm/internal/servercompat/catalog/pvf"
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"regexp"
	"sort"
	"strconv"
	"strings"
	"time"
	"unicode"
)

// 客户端文本表按优先级排列：先出现的表优先，避免同名 key 被别的域覆盖。
//
// 依据：work-cn/tools/rewrite_str.py 的 NAME_DOMAINS（生成 names.zh.json 时用的同一批
// 物品文本域），把 equipment/stackable 放在最前面。此通用表仅作回退，
// 不替代按物品定义读取名称域和引用键的校验。
//
// uv = 该客户端（DFO 115 内层 Script.inner.pvf）实际加载的那一套文本表；
// 汉化补丁（work-cn/tools/rewrite_str.py + build_patch.py）写回的也正是这些表。
var clientNameTables = []string{
	"string/equipment.uv.str",    // 装备名 name_<id>
	"string/stackable.uv.str",    // 堆叠物名 name_<id>
	"string/setequipment.uv.str", // 套装名
	"string/creature.uv.str",     // 宠物名
	"string/pet.uv.str",          // 宠物名（旧表）
	"string/skin.uv.str",         // 装扮名
	"string/cos.uv.str",          // 装扮名
	"string/itemshop.uv.str",     // 商城物品名
	"string/etc.uv.str",          // 杂项名
	"string/ui.uv.str",           // 品级名 common_rarity_<n>
	"string/character.uv.str",    // 职业名 growtype_name_<n>
}

// clientNamePrefixes 是 names.client.json 里保留的 key 前缀。
//
// 与 index.go 的 loadNames 一致：GM 工具只需要物品名、职业名、品级名三类，
// 其余（技能/任务/界面文本）在导出时就丢掉，成品文件从 66MB 降到 ~18MB。
var clientNamePrefixes = []string{namePrefix, growNamePrefix, rarityNamePrefix}

type itemNameEntry struct {
	Name       string `json:"name"`
	Original   string `json:"original"`
	ClientName string `json:"client_name"`
	Reference  string `json:"reference"`
	Path       string `json:"path"`
	Source     string `json:"name_source"`
	StackLimit uint32 `json:"stack_limit"`
}

type itemNameCatalog struct {
	Version int                      `json:"version"`
	Source  pvf.ArchiveSnapshot      `json:"source"`
	Items   map[string]itemNameEntry `json:"items"`
}

func itemNamePlaceholder(s string) bool {
	s = strings.ToLower(strings.Trim(strings.TrimSpace(s), "[]【】()（） "))
	switch s {
	case "测试", "test", "테스트", "后续确认", "待确认", "추후확인", "추후 확인":
		return true
	}
	return false
}

// 损坏文本不能盖过原名；资源路径也不是面向玩家的名称。
func itemNameUnusable(s string) bool {
	s = strings.TrimSpace(s)
	lower := strings.ToLower(s)
	return s == "" || strings.ContainsRune(s, '\ufffd') || strings.Contains(s, "??") ||
		(strings.ContainsAny(lower, "/\\") && (strings.HasSuffix(lower, ".equ") || strings.HasSuffix(lower, ".stk"))) ||
		!strings.ContainsFunc(s, func(r rune) bool { return unicode.IsLetter(r) || unicode.IsDigit(r) })
}

var itemPercentText = regexp.MustCompile(`(\d+)\s*프로`)

// 原文明确是百分比时，纠正旧补译把“프로”误译成英文 Pro 的情况。
func itemNamePercentFix(name, original string) string {
	for _, match := range itemPercentText.FindAllStringSubmatch(original, -1) {
		for _, suffix := range []string{" Pro", " pro", "Pro", "pro"} {
			name = strings.ReplaceAll(name, match[1]+suffix, match[1]+"%")
		}
	}
	return name
}

// 只复用相同原文且译文唯一的中文；冲突一旦出现，本轮不再选取任意一条。
func itemNameTranslations(uv, original map[string]string) map[string]string {
	translated, conflicts := map[string]string{}, map[string]bool{}
	for key, source := range original {
		name := uv[key]
		if itemNameUnusable(source) || itemNamePlaceholder(source) || itemNameUnusable(name) || itemNamePlaceholder(name) ||
			!strings.ContainsFunc(name, func(r rune) bool { return unicode.Is(unicode.Han, r) }) ||
			strings.ContainsFunc(name, func(r rune) bool { return unicode.Is(unicode.Hangul, r) }) || conflicts[source] {
			continue
		}
		if previous, ok := translated[source]; ok && previous != name {
			delete(translated, source)
			conflicts[source] = true
			continue
		}
		translated[source] = name
	}
	return translated
}

// buildItemNames 按定义中的真实名称引用导出，不再假定名称键必然是 name_<ID>。
func buildItemNames(p paths, source, output string) error {
	return buildItemDisplay(p, source, output, false)
}

// 汉化补丁写坏单张文本表时，名称与说明按缺失继续导出，不能让整批物品都没目录。
func clientStringTableOrSkip(a *pvf.Archive, path string, warned map[string]bool) map[string]string {
	table, err := clientStringTable(a, path)
	if err == nil {
		return table
	}
	if !warned[path] {
		warned[path] = true
		fmt.Fprintf(os.Stderr, "提示：客户端文本表 %s 不可读（%v），跳过\n", path, err)
	}
	return map[string]string{}
}

// 首次展示准备同时提取名称和说明，避免逐件重复解析同一脚本。
func buildItemDisplay(p paths, source, output string, withText bool) error {
	a, err := openGMArchive(source)
	if err != nil {
		return err
	}
	warnedTables := map[string]bool{}
	localized, originals, translations := map[string]map[string]string{}, map[string]map[string]string{}, map[string]map[string]string{}
	domainIndex, err := a.Tokens("list/n_string.lst")
	if err != nil {
		return err
	}
	domainPaths := map[string]string{}
	for i := 0; i+1 < len(domainIndex); i += 2 {
		if domainIndex[i].Type != 0 || domainIndex[i+1].Type != 6 {
			return fmt.Errorf("名称文本域索引格式无效")
		}
		domainPaths[strconv.Itoa(int(domainIndex[i].Value))] = strings.ToLower(domainIndex[i+1].Text)
	}
	loadDomain := func(domain string) error {
		if localized[domain] != nil {
			return nil
		}
		path := domainPaths[domain]
		if path == "" {
			return fmt.Errorf("名称文本域 %s 不在客户端索引中", domain)
		}
		uv := clientStringTableOrSkip(a, path, warnedTables)
		original := map[string]string{}
		originalPath := strings.TrimSuffix(path, ".uv.str") + ".kor.str"
		if _, exists := a.FindFile(originalPath); exists {
			original = clientStringTableOrSkip(a, originalPath, warnedTables)
		}
		localized[domain], originals[domain] = uv, original
		translations[domain] = itemNameTranslations(uv, original)
		return nil
	}
	ix := &ItemIndex{byID: map[uint32]int{}}
	if err = ix.loadItemsIndexFile(p.itemIndex, nil); err != nil {
		return err
	}
	ix.orderForArchive(a)
	labels := []string{"[name]", "[stack limit]"}
	tables := map[string]map[string]string{}
	if withText {
		labels = append(labels, "[basic explain]", "[detail explain]", "[flavor text]")
		for domain, name := range map[string]string{"3": "equipment", "13": "stackable"} {
			tables[domain] = clientStringTableOrSkip(a, "string/"+name+".uv.str", warnedTables)
		}
	}
	reader := pvf.NewSectionReader(a, labels...)
	texts := map[string]map[string]string{}
	started, reported := time.Now(), time.Now()
	c := itemNameCatalog{Version: 1, Source: a.Snapshot(), Items: map[string]itemNameEntry{}}
	for n, it := range ix.items {
		if time.Since(reported) >= 2*time.Second {
			fmt.Fprintf(os.Stderr, "GM_PROGRESS: 整理物品名称与说明：%d/%d，已用 %s\n", n, len(ix.items), time.Since(started).Round(time.Second))
			reported = time.Now()
		}
		needName := (it.Kind == "stackable" || it.Kind == "equipment") && it.ID != 0
		if !needName && !withText {
			continue
		}
		tokens, e := reader.Tokens(it.Path)
		if e != nil {
			if !needName {
				continue
			}
			return fmt.Errorf("读取物品 %d：%w", it.ID, e)
		}
		if withText {
			if fields := itemTextFields(tokens, tables); len(fields) > 0 {
				texts[idKey(it.ID)] = fields
			}
		}
		if !needName {
			continue
		}
		fields := avatarTokenFields(tokens)
		row := itemNameEntry{Path: it.Path, Source: "客户端名称字段"}
		domain := ""
		for _, t := range fields["[name]"] {
			if t.Type == 8 {
				row.Reference = t.Reference
				domain, _, _ = strings.Cut(strings.Trim(t.Reference, "<>"), "::")
				if e := loadDomain(domain); e != nil {
					return fmt.Errorf("物品 %d 的名称引用 %s：%w", it.ID, t.Reference, e)
				}
				key := nameKey(t.Reference)
				row.ClientName, row.Original = localized[domain][key], originals[domain][key]
				row.Name = row.ClientName
			} else if t.Type == 6 {
				row.Name, row.ClientName, row.Original = t.Text, t.Text, t.Text
			}
		}
		if itemNameUnusable(row.Name) || strings.ContainsFunc(row.Name, func(r rune) bool { return unicode.Is(unicode.Hangul, r) }) || (itemNamePlaceholder(row.Name) && !itemNameUnusable(row.Original) && !itemNamePlaceholder(row.Original)) {
			if name := translations[domain][row.Original]; name != "" {
				row.Name, row.Source = name, "相同原文的唯一客户端中文"
			} else if !itemNameUnusable(row.Original) {
				row.Name, row.Source = row.Original, "原始名称待补译"
			}
		}
		if itemNameUnusable(row.Name) || itemNamePlaceholder(row.Name) {
			row.Name, row.Source = fmt.Sprintf("名称缺失（%d）", it.ID), "原始定义名称缺失或损坏"
		}
		if n := avatarNumber(fields, "[stack limit]"); n > 0 {
			row.StackLimit = uint32(n)
		}
		c.Items[idKey(it.ID)] = row
	}
	b, err := json.Marshal(c)
	if err != nil {
		return err
	}
	if err = os.MkdirAll(filepath.Dir(output), 0755); err != nil {
		return err
	}
	if err = os.WriteFile(output+".tmp", b, 0644); err != nil {
		return err
	}
	if err = os.Rename(output+".tmp", output); err != nil {
		return err
	}
	if withText {
		b, err = json.Marshal(texts)
		if err != nil {
			return err
		}
		if err = os.WriteFile(p.itemText, b, 0600); err != nil {
			return err
		}
	}
	fmt.Printf("按原始定义导出 %d 件道具名称：%s\n", len(c.Items), output)
	return nil
}

// 编号补译同时核对原名和资源路径，避免不同客户端复用编号时串名。
type itemNameOverride struct {
	Name     string `json:"name"`
	Original string `json:"original"`
	Path     string `json:"path"`
	Source   string `json:"source"`
}

func loadItemNames(dir string) (map[string]itemNameEntry, error) {
	b, err := os.ReadFile(filepath.Join(dir, "item.names.source.json"))
	if os.IsNotExist(err) {
		return nil, nil
	}
	if err != nil {
		return nil, err
	}
	var c itemNameCatalog
	if err = json.Unmarshal(b, &c); err != nil {
		return nil, err
	}
	if c.Version != 1 {
		return nil, fmt.Errorf("道具名称目录版本无效")
	}
	b, err = os.ReadFile(filepath.Join(dir, "item.names.zh.json"))
	if err != nil {
		return nil, fmt.Errorf("读取道具中文补译：%w", err)
	}
	var tr avatarNameTranslations
	if err = json.Unmarshal(b, &tr); err != nil {
		return nil, err
	}
	if tr.Version != 1 || tr.CatalogSourceChecksum != c.Source.Checksum {
		return nil, fmt.Errorf("道具中文补译与资源版本不一致")
	}
	untranslated := 0
	for id, row := range c.Items {
		// 旧缓存中的纯符号同样走原名回退，避免只修导出而漏掉已有目录。
		if (itemNameUnusable(row.Name) || itemNamePlaceholder(row.Name)) && !itemNameUnusable(row.Original) && !itemNamePlaceholder(row.Original) {
			row.Name, row.Source = row.Original, "原始名称待补译"
		}
		n, translated := tr.Items[row.Name]
		if override, ok := tr.ItemOverrides[id]; ok && override.Original != "" && override.Original == row.Original && override.Path != "" && override.Path == row.Path {
			n = avatarNameTranslation{Name: override.Name, Source: override.Source}
			translated = true
		}
		if translated {
			if strings.TrimSpace(n.Name) == "" || strings.ContainsFunc(n.Name, func(r rune) bool { return unicode.Is(unicode.Hangul, r) }) {
				return nil, fmt.Errorf("道具 %s 名称补译未完成", id)
			}
			if !itemNameUnusable(n.Name) && !itemNamePlaceholder(n.Name) {
				row.Name, row.Source = n.Name, n.Source
			}
		}
		if strings.ContainsFunc(row.Name, func(r rune) bool { return unicode.Is(unicode.Hangul, r) }) {
			// 发布词典可能未覆盖用户的客户端。缺少显示名补译不应阻断
			// 整个索引；保留真实原文及来源，物品 ID/定义与发放规则不变。
			row.Source = "原始名称待补译（保留客户端原文）"
			untranslated++
		} else if row.Source == "原始名称待补译" {
			row.Source = "原始名称（暂无可靠中文译名）"
		}
		if itemNameUnusable(row.Name) || itemNamePlaceholder(row.Name) {
			row.Name, row.Source = "名称缺失（"+id+"）", "原始定义名称缺失或损坏"
		}
		if corrected := itemNamePercentFix(row.Name, row.Original); corrected != row.Name {
			row.Name, row.Source = corrected, "按原文修正百分比译名"
		}
		c.Items[id] = row
	}
	if untranslated > 0 {
		fmt.Fprintf(os.Stderr, "提示：%d 件道具缺少中文补译，保留客户端原名，可按物品 ID 检索\n", untranslated)
	}
	return c.Items, nil
}

// buildClientNames 从客户端内层 PVF 的文本表导出名字表。
//
// 文本表格式（string/*.uv.str，dataType=3）：UTF-16LE，每行 "key>value"，
// 以 // 开头的是注释行 —— 与 work-cn/tools/rewrite_str.py 的解析方式一致。
func readClientNames(pvfPath string) (NameTable, error) {
	return readClientStrings(pvfPath, hasWantedPrefix)
}

// readClientStrings 读取客户端文本表，只保留 want(key) 为真的键。
// readClientNames 是它的一个特例（只要物品名/职业名/品级名三类前缀）；
// 装备效果那边需要的是另一批键（`skill attack bonus rate` 这类词条名），
// 所以把过滤条件提出来，避免再写一遍解析。
func readClientStrings(pvfPath string, want func(string) bool) (NameTable, error) {
	a, err := openGMArchive(pvfPath)
	if err != nil {
		return nil, fmt.Errorf("打开客户端内层 PVF %s: %w", pvfPath, err)
	}
	return readStringsFrom(a, want), nil
}

// readStringsFrom 在已经打开的归档上读文本表，避免为了取词条名再开一份 760MB 的 PVF。
func readStringsFrom(a *pvf.Archive, want func(string) bool) NameTable {
	names := make(map[string]string, 512*1024)
	read := 0
	for _, table := range clientNameTables {
		text, err := a.ReadText(table)
		if err != nil {
			// 单张表缺失不影响其它表：PVF 版本差异下允许少表。
			fmt.Fprintf(os.Stderr, "提示：客户端文本表 %s 不可读（%v），跳过\n", table, err)
			continue
		}
		read++
		n := 0
		for _, line := range strings.Split(text, "\n") {
			line = strings.TrimRight(line, "\r")
			if line == "" || strings.HasPrefix(line, "//") {
				continue
			}
			i := strings.Index(line, ">")
			if i <= 0 {
				continue
			}
			key := strings.TrimSpace(line[:i])
			val := line[i+1:]
			if key == "" || val == "" || !want(key) {
				continue
			}
			if _, dup := names[key]; dup {
				continue // 先出现的表优先
			}
			// 只保留选中的文本，避免一个短标签让整张大文本表无法回收。
			names[strings.Clone(key)] = strings.Clone(val)
			n++
		}
		fmt.Fprintf(os.Stderr, "  客户端文本表 %-28s 新增 %d 条\n", table, n)
	}
	if read == 0 {
		return nil
	}
	return names
}

func buildClientNames(pvfPath, outPath string) (int, error) {
	names, err := readClientNames(pvfPath)
	if err != nil {
		return 0, err
	}
	if err := os.MkdirAll(filepath.Dir(outPath), 0o755); err != nil {
		return 0, err
	}
	f, err := os.OpenFile(outPath, os.O_CREATE|os.O_TRUNC|os.O_WRONLY, 0o644)
	if err != nil {
		return 0, err
	}
	w := bufio.NewWriterSize(f, 1<<20)
	// 直接按 key 排序写出，diff 时可读；格式与 names.zh.json 完全一致
	// （扁平 map，key -> 文本），所以 index.go 的 loadNames 不用改就能读。
	keys := make([]string, 0, len(names))
	for k := range names {
		keys = append(keys, k)
	}
	sort.Strings(keys)
	if _, err := w.WriteString("{"); err != nil {
		return 0, err
	}
	for i, k := range keys {
		if i > 0 {
			if err := w.WriteByte(','); err != nil {
				return 0, err
			}
		}
		kb, err := json.Marshal(k)
		if err != nil {
			return 0, err
		}
		vb, err := json.Marshal(names[k])
		if err != nil {
			return 0, err
		}
		if _, err := w.Write(kb); err != nil {
			return 0, err
		}
		if err := w.WriteByte(':'); err != nil {
			return 0, err
		}
		if _, err := w.Write(vb); err != nil {
			return 0, err
		}
	}
	if _, err := w.WriteString("}"); err != nil {
		return 0, err
	}
	if err := w.Flush(); err != nil {
		return 0, err
	}
	if err := f.Close(); err != nil {
		return 0, err
	}
	return len(names), nil
}

func hasWantedPrefix(key string) bool {
	for _, p := range clientNamePrefixes {
		if strings.HasPrefix(key, p) {
			return true
		}
	}
	return false
}

// slotMapEntry 是 equipment.slots.json 里一件装备的 [部位cell, 最低等级]。
// 用数组而不是对象，是为了让这张 12 万行的表尽量小（紧凑 JSON 约 3MB）。
type slotMapEntry struct {
	Cell  string `json:"cell"`  // [equipment type] 的真实 cell 文本，如 "[weapon]"
	Level int32  `json:"level"` // [minimum level]
}

// slotMapFile 是 equipment.slots.json 的顶层结构。
// rows 缺失/为 0 等级表示目录里没有该 cell（例如某件装备只有数值 cell）。
type slotMapFile struct {
	Source  string                  `json:"source"`
	BuiltAt string                  `json:"built_at"`
	Slots   map[string]slotMapEntry `json:"slots"`
}

// catalogRow 是装备目录里一行的最小子集。
// 结构对应 configs/equipment.current37.json / equipment-full.json：
//
//	{"ID":10018,"Path":"...","Fields":{"[equipment type]":[{"type":6,"text":"[coat]"}],
//	 "[minimum level]":[{"type":0,"value":20}]}}
type catalogRow struct {
	ID     uint32                 `json:"ID"`
	Fields map[string][]pvf.Token `json:"Fields"`
}

// buildEquipmentSlots 把若干份装备目录里的 [equipment type] / [minimum level]
// 合成一张 id -> 部位+等级的紧凑表。
//
// 传入的目录按顺序生效：先读的目录优先（后面目录只补缺）。
// 用法见 main.go 的 -build-data：先 configs/equipment.current37.json（服务端现役目录，
// 19,955 行），再补一份全量遍历目录（121,726 行）以提高物品库覆盖率。
func buildEquipmentSlots(outPath string, catalogPaths ...string) (int, []string, error) {
	slots := map[string]slotMapEntry{}
	used := []string{}
	for _, p := range catalogPaths {
		p = strings.TrimSpace(p)
		if p == "" {
			continue
		}
		if _, err := os.Stat(p); err != nil {
			fmt.Fprintf(os.Stderr, "提示：装备目录 %s 不存在，跳过\n", p)
			continue
		}
		n, err := absorbCatalogSlots(p, slots)
		if err != nil {
			return 0, used, fmt.Errorf("读取装备目录 %s: %w", p, err)
		}
		used = append(used, fmt.Sprintf("%s(%d 行新增)", p, n))
		fmt.Fprintf(os.Stderr, "  装备目录 %-70s 新增 %d 行\n", p, n)
	}
	if len(slots) == 0 {
		return 0, used, fmt.Errorf("没有任何装备目录可用，equipment.slots.json 未生成")
	}
	out := slotMapFile{
		Source:  strings.Join(used, " + "),
		BuiltAt: time.Now().Format(time.RFC3339),
		Slots:   slots,
	}
	b, err := json.Marshal(out)
	if err != nil {
		return 0, used, err
	}
	if err := os.MkdirAll(filepath.Dir(outPath), 0o755); err != nil {
		return 0, used, err
	}
	if err := os.WriteFile(outPath, b, 0o644); err != nil {
		return 0, used, err
	}
	return len(slots), used, nil
}

// absorbCatalogSlots 流式读取一份装备目录的 rows 数组，把它并进 slots（已有的不覆盖）。
// 文件最大 122MB，用 json.Decoder 逐行解码，避免再复制一份整体字节。
func absorbCatalogSlots(path string, slots map[string]slotMapEntry) (int, error) {
	f, err := os.Open(path)
	if err != nil {
		return 0, err
	}
	defer f.Close()
	dec := json.NewDecoder(bufio.NewReaderSize(f, 1<<20))
	// 顶层对象开括号
	if _, err := dec.Token(); err != nil {
		return 0, err
	}
	n := 0
	for dec.More() {
		keyTok, err := dec.Token()
		if err != nil {
			return 0, err
		}
		if key, _ := keyTok.(string); key != "rows" {
			var skip json.RawMessage
			if err := dec.Decode(&skip); err != nil {
				return 0, err
			}
			continue
		}
		// rows 数组开括号
		if _, err := dec.Token(); err != nil {
			return 0, err
		}
		for dec.More() {
			var row catalogRow
			if err := dec.Decode(&row); err != nil {
				return 0, err
			}
			cell := cellText(row.Fields["[equipment type]"])
			if row.ID == 0 || cell == "" {
				continue
			}
			k := strconv.FormatUint(uint64(row.ID), 10)
			if _, dup := slots[k]; dup {
				continue
			}
			slots[k] = slotMapEntry{Cell: cell, Level: cellInt(row.Fields["[minimum level]"])}
			n++
		}
		// rows 数组闭括号
		if _, err := dec.Token(); err != nil {
			return 0, err
		}
	}
	return n, nil
}

// loadSlotMap 读取 equipment.slots.json。文件不存在时返回空表而不是报错 ——
// 此时 GM 工具回落为"只用服务端现役装备目录"给装备分部位（见 refineEquipment）。
func loadSlotMap(path string) map[string]slotMapEntry {
	out := map[string]slotMapEntry{}
	if strings.TrimSpace(path) == "" {
		return out
	}
	b, err := os.ReadFile(path)
	if err != nil {
		return out
	}
	var f slotMapFile
	if err := json.Unmarshal(b, &f); err != nil {
		fmt.Fprintf(os.Stderr, "警告：装备部位表 %s 不是合法 JSON（%v），本次只用装备目录\n", path, err)
		return map[string]slotMapEntry{}
	}
	return f.Slots
}

// jobsMapFile 是 equipment.jobs.json 的顶层结构。
// 只收录**有职业限制**的物品（[usable job] 不含 [all]），没收录的一律按 [all] 处理——
// 大多数装备是通用的，这样表能保持在几百 KB。
type jobsMapFile struct {
	Source  string              `json:"source"`
	BuiltAt string              `json:"built_at"`
	All     int                 `json:"all"` // 统计：通用物品件数
	Jobs    map[string][]string `json:"jobs"`
}

// loadJobsMap 读取 equipment.jobs.json；缺失时返回空表，
// 此时索引会把所有物品当作 [all]（可被任何职业筛到），不会出现"按职业筛永远 0 件"。
func loadJobsMap(path string) map[string][]string {
	if strings.TrimSpace(path) == "" {
		return nil
	}
	b, err := os.ReadFile(path)
	if err != nil {
		return nil
	}
	var f jobsMapFile
	if err := json.Unmarshal(b, &f); err != nil {
		fmt.Fprintf(os.Stderr, "警告：职业限制表 %s 不是合法 JSON（%v），本次把所有物品按通用处理\n", path, err)
		return nil
	}
	return f.Jobs
}

// rarityMapFile 是 item.rarity.json 的顶层结构：每件物品的 [rarity] 原始值。
// 客户端目录里绝大多数物品没有品质（索引里是 -1），这里补全后才谈得上品质筛选和配色。
type rarityMapFile struct {
	Source  string           `json:"source"`
	BuiltAt string           `json:"built_at"`
	Rarity  map[string]int32 `json:"rarity"`
}

// loadRarityMap 读取 item.rarity.json；缺失时返回 nil，索引保持原样（品质仍为 -1）。
func loadRarityMap(path string) map[string]int32 {
	if strings.TrimSpace(path) == "" {
		return nil
	}
	b, err := os.ReadFile(path)
	if err != nil {
		return nil
	}
	var f rarityMapFile
	if err := json.Unmarshal(b, &f); err != nil {
		fmt.Fprintf(os.Stderr, "警告：品质表 %s 不是合法 JSON（%v），本次品质沿用物品库里的值\n", path, err)
		return nil
	}
	return f.Rarity
}

// loadAppendageTexts 读取 item.appendage.json（appendage_<N> → 文本）。
// 只有几百条、几十 KB，所以导出时直接读全量，把解析结果烘焙进详情表，运行时不再加载。
func loadAppendageTexts(path string) map[string]string {
	if strings.TrimSpace(path) == "" {
		return nil
	}
	b, err := os.ReadFile(path)
	if err != nil {
		return nil
	}
	var f struct {
		Texts map[string]string `json:"texts"`
	}
	if err := json.Unmarshal(b, &f); err != nil {
		fmt.Fprintf(os.Stderr, "警告：appendage 文本表 %s 不是合法 JSON（%v），触发效果里的引用将显示编号\n", path, err)
		return nil
	}
	return f.Texts
}

// itemTextStore 保存物品说明文本表（item.text.json）。
//
// 表有 12 万件条目、约 14 MB，全解析成 Go map 要几十 MB 内存且平时用不到，
// 所以只留原始字节，按需在其中定位某件物品的片段再解析那一段 —— 单次查找是内存扫描，
// 比解析整表快得多，内存占用也只有原文件大小。
type itemTextStore struct {
	raw []byte
}

func loadItemTextStore(path string) *itemTextStore {
	if strings.TrimSpace(path) == "" {
		return nil
	}
	raw, err := os.ReadFile(path)
	if err != nil {
		return nil
	}
	return &itemTextStore{raw: raw}
}

// texts 返回该物品的基础说明（b）、详细说明（d）、物品背景（f）；没有则返回空串。
func (s *itemTextStore) texts(id uint32) (basic, detail, flavor string) {
	if s == nil || len(s.raw) == 0 {
		return "", "", ""
	}
	needle := []byte(`"` + strconv.FormatUint(uint64(id), 10) + `":{`)
	i := bytes.Index(s.raw, needle)
	if i < 0 {
		return "", "", ""
	}
	// 从对象起点解码一个 JSON 值，说明中的花括号与转义引号不能截断整段文本。
	start := i + len(needle) - 1
	var fields map[string]string
	if json.NewDecoder(bytes.NewReader(s.raw[start:])).Decode(&fields) != nil {
		return "", "", ""
	}
	return fields["b"], fields["d"], fields["f"]
}

// detailMapFile 是 item.detail.json 的顶层结构：装备参数按位置存成 "值|值|…"，
// 尾部空值已裁掉，所以每行的长度可以短于 Fields。顺序与 detailExportFields 一致。
type detailMapFile struct {
	Source  string            `json:"source"`
	BuiltAt string            `json:"built_at"`
	Fields  []string          `json:"fields"`
	Items   map[string]string `json:"items"`
}

// loadDetailMap 读取 item.detail.json；缺失时返回 nil，
// 详情卡会退回"装备目录里那 3174 件"，其余物品只显示基础信息。
func loadDetailMap(path string) *detailMapFile {
	if strings.TrimSpace(path) == "" {
		return nil
	}
	b, err := os.ReadFile(path)
	if err != nil {
		return nil
	}
	var f detailMapFile
	if err := json.Unmarshal(b, &f); err != nil {
		fmt.Fprintf(os.Stderr, "警告：详情表 %s 不是合法 JSON（%v），本次详情卡只显示基础信息\n", path, err)
		return nil
	}
	return &f
}
