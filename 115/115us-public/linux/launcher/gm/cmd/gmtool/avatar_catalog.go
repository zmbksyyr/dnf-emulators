package main

import (
	"bufio"
	"bytes"
	"compress/zlib"
	"crypto/sha256"
	"dfolauncher/gm/internal/servercompat/catalog/pvf"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"sort"
	"strconv"
	"strings"
	"time"
	"unicode"
)

// 每条原始定义独立压缩；详情按偏移读取，不常驻加载全部字段。
type avatarCatalogEntry struct {
	Name           string   `json:"name"`
	NameSource     string   `json:"name_source"`
	NameKey        string   `json:"name_key,omitempty"`
	TranslationKey string   `json:"translation_key,omitempty"`
	Path           string   `json:"path"`
	Jobs           []string `json:"jobs"`
	Part           string   `json:"part"`
	Level          int32    `json:"level"`
	Grade          int32    `json:"grade"`
	Rarity         int32    `json:"rarity"`
	Offset         int64    `json:"offset"`
	Size           int      `json:"size"`
}

type avatarCatalogFile struct {
	ClientPVF  string                        `json:"client_pvf,omitempty"`
	Version    int                           `json:"version"`
	Source     pvf.ArchiveSnapshot           `json:"source"`
	Built      string                        `json:"built_at"`
	Records    string                        `json:"records"`
	Counts     map[string]int                `json:"counts"`
	Issues     map[string][]string           `json:"issues"`
	Unresolved map[string]int                `json:"unresolved_references"`
	Items      map[string]avatarCatalogEntry `json:"items"`
	recordPath string
	namesZH    map[string]avatarNameTranslation
}

type avatarNameTranslation struct {
	Name   string `json:"name"`
	Source string `json:"source"`
}

type avatarNameTranslations struct {
	OriginalSourceChecksum string                           `json:"original_source_checksum,omitempty"`
	Version                int                              `json:"version"`
	CatalogSourceChecksum  string                           `json:"catalog_source_checksum"`
	Items                  map[string]avatarNameTranslation `json:"items"`
	ItemOverrides          map[string]itemNameOverride      `json:"item_overrides,omitempty"`
}

type avatarRawRecord struct {
	Path   string      `json:"path"`
	SHA256 string      `json:"sha256"`
	Raw    []byte      `json:"raw"`
	Tokens []pvf.Token `json:"tokens"`
}

var avatarPartLabels = map[string]string{
	"[hat avatar]": "帽子", "[hair avatar]": "头发", "[face avatar]": "脸部", "[breast avatar]": "胸部",
	"[coat avatar]": "上衣", "[pants avatar]": "下装", "[waist avatar]": "腰部", "[shoes avatar]": "鞋子",
	"[skin avatar]": "皮肤", "[weapon avatar]": "武器装扮", "[aurora avatar]": "光环",
}

func avatarTokenFields(tokens []pvf.Token) map[string][]pvf.Token {
	fields := map[string][]pvf.Token{}
	key := ""
	for _, t := range tokens {
		if t.Type == 3 && strings.HasPrefix(t.Text, "[") {
			key = t.Text
			continue
		}
		if key != "" {
			fields[key] = append(fields[key], t)
		}
	}
	return fields
}

func avatarNumber(fields map[string][]pvf.Token, key string) int32 {
	for _, t := range fields[key] {
		if t.Type == 0 {
			return t.Value
		}
	}
	return -1
}

func avatarStringTable(a *pvf.Archive, path string) (map[string]string, error) {
	s, err := a.ReadText(path)
	if err != nil {
		return nil, err
	}
	m := map[string]string{}
	for _, line := range strings.Split(s, "\n") {
		line = strings.TrimPrefix(strings.TrimSpace(line), "\ufeff")
		if strings.HasPrefix(line, "//") {
			continue
		}
		if i := strings.IndexByte(line, '>'); i > 0 {
			m[strings.TrimSpace(line[:i])] = strings.TrimSpace(line[i+1:])
		}
	}
	return m, nil
}

func buildAvatarCatalog(p paths, source, out string) error {
	a, err := openGMArchive(source)
	if err != nil {
		return err
	}
	idx := &ItemIndex{byID: map[uint32]int{}}
	if err = idx.loadItemsIndexFile(p.itemIndex, nil); err != nil {
		return err
	}
	uv, err := avatarStringTable(a, "string/equipment.uv.str")
	if err != nil {
		return err
	}
	kor, err := avatarStringTable(a, "string/equipment.kor.str")
	if err != nil {
		return err
	}
	// 仅同一原文、唯一已有中文译文可以复用；冲突保留韩文原名。
	translations, translationKeys := map[string]string{}, map[string]string{}
	for key, original := range kor {
		translated := uv[key]
		if original == "" || strings.ContainsFunc(translated, func(r rune) bool { return unicode.Is(unicode.Hangul, r) }) || !strings.ContainsFunc(translated, func(r rune) bool { return unicode.Is(unicode.Han, r) }) {
			continue
		}
		if old, ok := translations[original]; ok && old != translated {
			translations[original] = ""
			continue
		}
		translations[original] = translated
		if old := translationKeys[original]; old == "" || key < old {
			translationKeys[original] = key
		}
	}
	f := avatarCatalogFile{Version: 1, Source: a.Snapshot(), Built: time.Now().Format(time.RFC3339), Counts: map[string]int{}, Issues: map[string][]string{}, Unresolved: map[string]int{}, Items: map[string]avatarCatalogEntry{}}
	paths := map[string]string{}
	for _, it := range idx.items {
		if it.Kind == "avatar" {
			paths[idKey(it.ID)] = it.Path
			f.Counts["索引时装"]++
		}
	}
	// 用完整归档路径核对索引覆盖，未注册资源不自动加入可发放列表。
	known := map[string]bool{}
	for _, path := range paths {
		known[strings.ToLower(path)] = true
	}
	for file := range a.AllFiles() {
		path := strings.ToLower(file.ArchivePath)
		if strings.HasSuffix(path, ".equ") && (strings.Contains(path, "/avatar/") || strings.Contains(path, "/at_avatar/")) {
			f.Counts["归档时装定义"]++
			if !known[path] {
				f.Issues["索引外定义"] = append(f.Issues["索引外定义"], file.ArchivePath)
			}
		}
	}
	if err = os.MkdirAll(out, 0755); err != nil {
		return err
	}
	// 内容文件使用版本名，目录清单最后写入，避免失败时破坏已发布数据。
	var records *os.File
	var writer io.Writer = io.Discard
	if p.lazyDetails {
		f.Version, f.ClientPVF = 2, source
	} else {
		f.Records = "avatar.records-" + time.Now().Format("20060102-150405") + ".bin"
		records, err = os.Create(filepath.Join(out, f.Records))
		if err != nil {
			return err
		}
		defer records.Close()
		writer = records
	}
	w := bufio.NewWriterSize(writer, 1<<20)
	var compressed bytes.Buffer
	zw, _ := zlib.NewWriterLevel(&compressed, zlib.BestSpeed)
	var offset int64
	writeRecord := func(path string) (int64, int, []pvf.Token, error) {
		tokens, e := a.Tokens(path)
		if e != nil {
			return 0, 0, nil, e
		}
		if p.lazyDetails {
			return 0, 0, tokens, nil
		}
		raw, e := a.ReadRaw(path)
		if e != nil {
			return 0, 0, nil, e
		}
		sum := sha256.Sum256(raw)
		for i := range tokens {
			if tokens[i].Type == 8 {
				key := nameKey(tokens[i].Reference)
				// 域号也是引用身份的一部分，不能因键名相同套用其它域的文本。
				if strings.HasPrefix(tokens[i].Reference, "<3::") {
					tokens[i].Text = uv[key]
					if tokens[i].Text == "" {
						tokens[i].Text = kor[key]
					}
				}
				if tokens[i].Text == "" {
					f.Counts["未解析本地化引用"]++
					f.Unresolved[tokens[i].Reference]++
				}
			}
		}
		compressed.Reset()
		zw.Reset(&compressed)
		if e = json.NewEncoder(zw).Encode(avatarRawRecord{path, hex.EncodeToString(sum[:]), raw, tokens}); e != nil {
			return 0, 0, nil, e
		}
		if e = zw.Close(); e != nil {
			return 0, 0, nil, e
		}
		n, e := w.Write(compressed.Bytes())
		start := offset
		offset += int64(n)
		return start, n, tokens, e
	}
	keys := make([]string, 0, len(paths))
	for key := range paths {
		keys = append(keys, key)
	}
	sort.Strings(keys)
	for n, key := range keys {
		path := paths[key]
		start, size, tokens, e := writeRecord(path)
		if e != nil {
			f.Issues["定义读取失败"] = append(f.Issues["定义读取失败"], key+": "+e.Error())
			continue
		}
		fields := avatarTokenFields(tokens)
		entry := avatarCatalogEntry{Path: path, Offset: start, Size: size, Level: avatarNumber(fields, "[minimum level]"), Grade: avatarNumber(fields, "[grade]"), Rarity: avatarNumber(fields, "[rarity]"), Part: cellText(fields["[equipment type]"])}
		for _, t := range fields["[usable job]"] {
			if t.Text != "" {
				entry.Jobs = append(entry.Jobs, t.Text)
			}
		}
		for _, t := range fields["[name]"] {
			if t.Type == 8 {
				entry.NameKey = nameKey(t.Reference)
				if !strings.HasPrefix(t.Reference, "<3::") {
					continue
				}
				entry.Name = uv[entry.NameKey]
				entry.NameSource = "客户端当前语言"
				if entry.Name == "" {
					original := kor[entry.NameKey]
					if translated := translations[original]; translated != "" {
						entry.Name = translated
						entry.NameSource = "同原名唯一中文译名"
						entry.TranslationKey = translationKeys[original]
					} else if original != "" {
						entry.Name = original
						entry.NameSource = "韩文原名"
					}
				}
			} else if t.Text != "" {
				entry.Name = t.Text
				entry.NameSource = "定义原文"
			}
		}
		if entry.Name == "" {
			entry.NameSource = "名称文本缺失"
			if entry.NameKey == "" {
				entry.NameSource = "定义未命名"
			}
			entry.Name = entry.NameSource + " #" + key
			f.Issues["名称未解析"] = append(f.Issues["名称未解析"], key)
		}
		f.Counts[entry.NameSource]++
		f.Counts["成功读取"]++
		if len(entry.Jobs) == 0 {
			f.Issues["未声明适用职业"] = append(f.Issues["未声明适用职业"], key)
		}
		if entry.Rarity < 0 {
			f.Counts["未声明品质"]++
		}
		f.Items[key] = entry
		if n%20000 == 0 {
			fmt.Printf("已提取时装 %d / %d\n", n, len(keys))
		}
	}
	// 索引外的默认装扮、辅助定义同样归档；保留路径和偏移供审计。
	extra := map[string][2]int64{}
	for _, path := range f.Issues["索引外定义"] {
		start, size, _, e := writeRecord(path)
		if e != nil {
			f.Issues["索引外读取失败"] = append(f.Issues["索引外读取失败"], path+": "+e.Error())
		} else {
			extra[path] = [2]int64{start, int64(size)}
		}
	}
	if err = w.Flush(); err != nil {
		return err
	}
	if records != nil {
		if err = records.Close(); err != nil {
			return err
		}
	}
	writeJSON := func(name string, value any) error {
		b, e := json.Marshal(value)
		if e != nil {
			return e
		}
		return os.WriteFile(filepath.Join(out, name), b, 0644)
	}
	if err = writeJSON("avatar.extra.json", extra); err != nil {
		return err
	}
	if err = writeJSON("avatar.catalog.json", f); err != nil {
		return err
	}
	b, _ := json.Marshal(f.Counts)
	fmt.Printf("提取统计：%s\n", b)
	if len(f.Issues["定义读取失败"])+len(f.Issues["索引外读取失败"]) > 0 {
		return fmt.Errorf("存在读取失败，禁止发布，请检查目录清单")
	}
	return nil
}

func loadAvatarCatalog(dir string) (*avatarCatalogFile, error) {
	file, err := os.Open(filepath.Join(dir, "avatar.catalog.json"))
	if os.IsNotExist(err) {
		return nil, nil
	}
	if err != nil {
		return nil, err
	}
	defer file.Close()
	var catalog avatarCatalogFile
	if err = json.NewDecoder(file).Decode(&catalog); err != nil {
		return nil, err
	}
	if (catalog.Version != 1 && catalog.Version != 2) || (catalog.Version == 1 && filepath.Base(catalog.Records) != catalog.Records) || (catalog.Version == 2 && catalog.ClientPVF == "") {
		return nil, fmt.Errorf("时装目录版本或记录路径无效")
	}
	if len(catalog.Issues["定义读取失败"])+len(catalog.Issues["索引外读取失败"]) > 0 || len(catalog.Items) != catalog.Counts["索引时装"] {
		return nil, fmt.Errorf("时装目录不完整，请重新提取")
	}
	catalog.recordPath = filepath.Join(dir, catalog.Records)
	if catalog.Version == 1 {
		if _, err = os.Stat(catalog.recordPath); err != nil {
			return nil, err
		}
	}
	translationFile, err := os.Open(filepath.Join(dir, "avatar.names.zh.json"))
	if err == nil {
		defer translationFile.Close()
		var translations avatarNameTranslations
		if err = json.NewDecoder(translationFile).Decode(&translations); err != nil {
			return nil, fmt.Errorf("读取时装中文补译表：%w", err)
		}
		if translations.Version != 1 || translations.CatalogSourceChecksum != catalog.Source.Checksum {
			return nil, fmt.Errorf("时装中文补译表与当前资源版本不一致")
		}
		for original, entry := range translations.Items {
			if original == "" || strings.TrimSpace(entry.Name) == "" || strings.ContainsFunc(entry.Name, func(r rune) bool { return unicode.Is(unicode.Hangul, r) }) {
				return nil, fmt.Errorf("时装中文补译表包含空名或未译韩文")
			}
		}
		catalog.namesZH = translations.Items
	} else if !os.IsNotExist(err) {
		return nil, err
	}
	return &catalog, nil
}

func (c *avatarCatalogFile) read(id uint32) (*avatarRawRecord, error) {
	e, ok := c.Items[idKey(id)]
	if !ok {
		return nil, fmt.Errorf("缺少时装定义 %d", id)
	}
	if c.Version == 2 {
		a, err := openGMArchive(c.ClientPVF)
		if err != nil {
			return nil, err
		}
		if a.Snapshot().Checksum != c.Source.Checksum {
			return nil, fmt.Errorf("客户端资源已变化，请重新打开 GM")
		}
		raw, err := a.ReadRaw(e.Path)
		if err != nil {
			return nil, err
		}
		tokens, err := a.Tokens(e.Path)
		if err != nil {
			return nil, err
		}
		texts, err := clientStringTable(a, "string/equipment.uv.str")
		if err != nil {
			return nil, err
		}
		for i := range tokens {
			if strings.HasPrefix(tokens[i].Reference, "<3::") {
				tokens[i].Text = texts[nameKey(tokens[i].Reference)]
			}
		}
		sum := sha256.Sum256(raw)
		return &avatarRawRecord{Path: e.Path, SHA256: hex.EncodeToString(sum[:]), Raw: raw, Tokens: tokens}, nil
	}
	f, err := os.Open(c.recordPath)
	if err != nil {
		return nil, err
	}
	defer f.Close()
	r, err := zlib.NewReader(io.NewSectionReader(f, e.Offset, int64(e.Size)))
	if err != nil {
		return nil, err
	}
	defer r.Close()
	var record avatarRawRecord
	if err = json.NewDecoder(r).Decode(&record); err != nil {
		return nil, err
	}
	sum := sha256.Sum256(record.Raw)
	if hex.EncodeToString(sum[:]) != record.SHA256 {
		return nil, fmt.Errorf("时装定义校验失败 %d", id)
	}
	return &record, nil
}

func (ix *ItemIndex) applyAvatarCatalog(it *ItemEntry) {
	if ix.avatarCatalog == nil {
		return
	}
	e, ok := ix.avatarCatalog.Items[strconv.FormatUint(uint64(it.ID), 10)]
	if !ok {
		return
	}
	it.Name, it.NameSource, it.Jobs = e.Name, e.NameSource, e.Jobs
	if translated, ok := ix.avatarCatalog.namesZH[e.Name]; ok {
		it.NameOriginal = e.Name
		it.Name, it.NameSource = translated.Name, translated.Source
	}
	it.Rarity, it.RarityLabel = e.Rarity, ix.rarityLabel(e.Rarity)
	it.Level, it.Grade, it.Type = e.Level, e.Grade, e.Part
	if label := avatarPartLabels[e.Part]; label != "" {
		it.TypeLabel = "时装 · " + label
	}
}

// 离线验收目录与全部记录，无数据库连接，也不启动应用。
func checkAvatarCatalog(p paths, dir string) error {
	c, err := loadAvatarCatalog(dir)
	if err != nil {
		return err
	}
	if c == nil {
		return fmt.Errorf("未找到时装目录")
	}
	idx := &ItemIndex{byID: map[uint32]int{}, avatarCatalog: c}
	if err = idx.loadItemsIndexFile(p.itemIndex, nil); err != nil {
		return err
	}
	idx.finish()
	count := 0
	localized := 0
	for _, it := range idx.items {
		if it.Kind != "avatar" {
			continue
		}
		count++
		if len(c.namesZH) > 0 && strings.ContainsFunc(it.Name, func(r rune) bool { return unicode.Is(unicode.Hangul, r) }) {
			return fmt.Errorf("时装 %d 的展示名称仍含韩文", it.ID)
		}
		if it.NameOriginal != "" {
			localized++
		}
		r, e := c.read(it.ID)
		if e != nil {
			return e
		}
		fields := avatarTokenFields(r.Tokens)
		if r.Path != it.Path || it.Name == "" || it.Rarity != avatarNumber(fields, "[rarity]") || it.Type != cellText(fields["[equipment type]"]) {
			return fmt.Errorf("时装 %d 的目录与原始定义不一致", it.ID)
		}
	}
	if count != len(c.Items) || count != c.Counts["索引时装"] {
		return fmt.Errorf("时装目录覆盖数量不一致")
	}
	// 同时验证详情组装接口，避免导出正确但展示链路仍漏接。
	s := &server{index: idx}
	for _, id := range []uint32{105550357, 105550360, 1610002} {
		if _, ok := idx.Get(id); !ok {
			continue
		}
		detail, e := s.bridgeItemDetail(id)
		if e != nil {
			return e
		}
		data := detail.(map[string]any)
		delete(data, "definition_tokens")
		b, _ := json.Marshal(data)
		fmt.Printf("详情核对：%s\n", b)
	}
	fmt.Printf("时装目录验收通过：%d 件，名称、原始定义校验和、部位、品质及详情链路一致\n", count)
	if len(c.namesZH) > 0 {
		fmt.Printf("中文展示验收通过：%d 件使用中文补译或术语统一，全目录展示名称无韩文\n", localized)
	}
	return nil
}
