// [115US-NEW:gmlocal] 二开新增（上游基线无此文件）
package main

// 本地资源管线：读取客户端 Script.pvf（+汉化词典），现场构建物品索引并落盘缓存；
// 二次启动直接读缓存（指纹=客户端文件 stat）。名称/部位/职业/品级/图标全部本地解析。
//
// 管线提炼自单机 gmtool（client_resources.go / index.go / names.go / icon.go），
// 裁剪掉翻译流水线与装备数值明细，保留 GM 发放所需的最小集。

import (
	"bufio"
	"crypto/sha256"
	"encoding/base64"
	"encoding/json"
	"errors"
	"fmt"
	"io/fs"
	"os"
	"path/filepath"
	"runtime"
	"runtime/debug"
	"sort"
	"strconv"
	"strings"
	"sync"

	"dfolauncher/gm/internal/npkicon"
	"dfolauncher/gm/internal/servercompat/catalog"
	"dfolauncher/gm/internal/servercompat/catalog/pvf"
)

// ---------------------------------------------------------------------------
// 分类表（与 gmtool/index.go 一致）
// ---------------------------------------------------------------------------

const (
	typeConsumable = "consumable"
	typeMaterial   = "material"
	typeQuest      = "quest"
	typeProfession = "profession"
	typeEmblem     = "emblem"
	typeEquipment  = "equipment"
	typeOther      = "other"
)

var orderedTypes = []struct {
	Key   string `json:"key"`
	Label string `json:"label"`
}{
	{typeConsumable, "消耗品"},
	{typeMaterial, "材料"},
	{typeQuest, "任务"},
	{typeProfession, "副职业"},
	{typeEmblem, "徽章"},
	{typeEquipment, "装备"},
	{typeOther, "其它"},
}

var stackableTypeKeys = map[string]string{
	"[waste]":               typeConsumable,
	"[throw]":               typeConsumable,
	"[booster]":             typeConsumable,
	"[booster selection]":   typeConsumable,
	"[booster random]":      typeConsumable,
	"[cera package]":        typeConsumable,
	"[usable cera package]": typeConsumable,
	"[etc]":                 typeConsumable,
	"[contract]":            typeConsumable,
	"[recipe]":              typeConsumable,
	"[material]":            typeMaterial,
	"[upgrade limit cube]":  typeMaterial,
	"[quest]":               typeQuest,
	"[quest receive]":       typeQuest,
	"[material expert job]": typeProfession,
	"[avatar emblem]":       typeEmblem,
}

var stackableDisplayTypes = []struct {
	Key   string
	Label string
}{
	{"[waste]", "消耗品"},
	{"[material]", "材料"},
	{"[booster]", "礼盒"},
	{"[booster selection]", "自选礼盒"},
	{"[booster random]", "随机礼盒"},
	{"[cera booster]", "商城礼盒"},
	{"[cera package]", "商城礼包"},
	{"[usable cera package]", "可使用商城礼包"},
	{"[grouped random box]", "组合随机礼盒"},
	{"[avatar emblem]", "装扮徽章"},
	{"[auto enchant]", "附魔宝珠"},
	{"[enchant waste]", "附魔道具"},
	{"[recipe]", "配方"},
	{"[material expert job]", "副职业材料"},
	{"[contract]", "契约"},
	{"[dye]", "染色剂"},
	{"[feed]", "宠物饲料"},
	{"[throw]", "投掷道具"},
	{"[town and dungeon]", "城镇与地下城道具"},
	{"[expert town potion]", "副职业药剂"},
	{"[town status potion]", "城镇药剂"},
	{"[teleport potion]", "传送药剂"},
	{"[npc teleport potion]", "NPC传送药剂"},
	{"[unlimited waste]", "不限次数消耗品"},
	{"[unlimited town and dungeon]", "不限次数城镇与地下城道具"},
	{"[etc]", "特殊功能道具"},
	{"[upgradable legacy]", "升级抽奖道具"},
	{"[quest]", "任务物品"},
	{"[disguise]", "变身道具"},
	{"[legacy]", "旧式袖珍罐"},
	{"[dungeon and life recipe]", "生活制作图"},
	{"[only effect]", "特效道具"},
	{"[getitem use action]", "获取动作道具"},
	{"[upgrade limit cube]", "限定升级晶体"},
	{"[achievement item]", "成就道具"},
	{"[rune]", "符文"},
	{"[quest receive]", "任务接取道具"},
	{"[random disguise]", "随机变身道具"},
	{"[virtual]", "虚拟道具"},
	{"[scale effect]", "缩放特效道具"},
	{"[multi upgradable legacy]", "多重升级抽奖道具"},
	{"[dungeon and life booster]", "生活礼盒"},
	{"[primeval legacy item change tickets]", "太初袖珍罐物品转换券"},
	{"[monster tarot card]", "怪物塔罗牌"},
	{"[flag gem]", "守护珠"},
	{"[waste instant item]", "即时消耗品"},
	{"[guild contents]", "公会道具"},
	{"[consumption]", "消耗型道具"},
	{"[comsumption]", "消耗型道具（旧类型）"},
	{"[smart drop]", "智能掉落道具"},
	{"[set]", "套装道具"},
	{"[creature expitem]", "宠物经验道具"},
	{"[stackable]", "通用堆叠道具"},
	{"[global effect]", "全局特效道具"},
	{"[booster item crafting]", "礼盒制作道具"},
	{"[creature]", "宠物道具"},
	{"[remodel lottery]", "改造抽奖道具"},
	{"[stackable legacy]", "堆叠袖珍罐"},
	{"[unlimited etc]", "不限次数功能道具"},
	{"[apc legacy]", "APC袖珍罐"},
	{"[epic equipment transform]", "史诗装备转换道具"},
	{"[multi upgradable legacy bonus cera]", "多重升级抽奖点券奖励"},
	{"[item upgrad buff usual upgrade]", "物品升级增益道具"},
	{"[material instant item]", "即时材料道具"},
}

func stackableDisplayLabel(key string) string {
	for _, row := range stackableDisplayTypes {
		if row.Key == key {
			return row.Label
		}
	}
	if key == "" {
		return "未标注类型"
	}
	return "未识别类型 " + key
}

func classifyStackable(stackType string) (key, label string) {
	if k, ok := stackableTypeKeys[stackType]; ok {
		return k, labelOf(k)
	}
	return typeConsumable, labelOf(typeConsumable)
}

func labelOf(key string) string {
	for _, t := range orderedTypes {
		if t.Key == key {
			return t.Label
		}
	}
	return key
}

var equipmentSlotOrder = []string{
	"武器", "称号", "上衣", "头肩", "下装", "鞋", "腰带",
	"项链", "手镯", "戒指", "辅助装备", "魔法石", "辅助武器", "耳环",
}

type equipmentSlotCell struct {
	cell  string
	slot  string
	group string
}

var equipmentSlotCells = []equipmentSlotCell{
	{"[weapon]", "武器", "武器"},
	{"[title name]", "称号", "称号"},
	{"[coat]", "上衣", "防具"},
	{"[shoulder]", "头肩", "防具"},
	{"[pants]", "下装", "防具"},
	{"[shoes]", "鞋", "防具"},
	{"[waist]", "腰带", "防具"},
	{"[amulet]", "项链", "首饰"},
	{"[wrist]", "手镯", "首饰"},
	{"[ring]", "戒指", "首饰"},
	{"[support]", "辅助装备", "特殊装备"},
	{"[magic stone]", "魔法石", "特殊装备"},
	{"[support weapon]", "辅助武器", "特殊装备"},
	{"[earring]", "耳环", "特殊装备"},
}

const (
	slotOther    = "其它装备"
	slotAvatar   = "时装"
	groupOther   = "其它"
	groupAvatar  = "时装"
	avatarSuffix = " avatar]"
)

func slotOfEquipmentCell(cell string) (slot, group string) {
	for _, e := range equipmentSlotCells {
		if e.cell == cell {
			return e.slot, e.group
		}
	}
	if strings.HasSuffix(cell, avatarSuffix) {
		return slotAvatar, groupAvatar
	}
	return slotOther, groupOther
}

var defaultRarityLabels = []string{
	"普通", "高级", "稀有", "神器", "史诗", "勇者", "传说", "神话", "太初",
}

var levelBands = []struct {
	Key   string `json:"key"`
	Label string `json:"label"`
	Min   int    `json:"min"`
	Max   int    `json:"max"`
}{
	{"~20", "≤20", 0, 20},
	{"21-50", "21-50", 21, 50},
	{"51-80", "51-80", 51, 80},
	{"81-100", "81-100", 81, 100},
	{"101-110", "101-110", 101, 110},
	{"111-115", "111-115", 111, 115},
	{"116+", "116+", 116, 0},
}

var clientNameTables = []string{
	"string/equipment.uv.str",
	"string/stackable.uv.str",
	"string/setequipment.uv.str",
	"string/creature.uv.str",
	"string/pet.uv.str",
	"string/skin.uv.str",
	"string/cos.uv.str",
	"string/itemshop.uv.str",
	"string/etc.uv.str",
	"string/ui.uv.str",
	"string/character.uv.str",
}

// ---------------------------------------------------------------------------
// 数据结构
// ---------------------------------------------------------------------------

type resourceState string

const (
	resIdle      resourceState = "idle"
	resPreparing resourceState = "preparing"
	resReady     resourceState = "ready"
	resFailed    resourceState = "failed"
)

// itemRow 是缓存里的一件物品（JSON 用短键控制体积）。
type itemRow struct {
	ID         uint32   `json:"i"`
	Kind       string   `json:"k"`
	Name       string   `json:"n"`
	Path       string   `json:"p,omitempty"`
	Type       string   `json:"t,omitempty"`
	TypeKey    string   `json:"tk,omitempty"`
	TypeLabel  string   `json:"tl,omitempty"`
	Slot       string   `json:"s,omitempty"`
	Group      string   `json:"g,omitempty"`
	Level      int32    `json:"lv,omitempty"`
	Rarity     int32    `json:"r,omitempty"`
	HasRarity  bool     `json:"hr,omitempty"`
	StackLimit uint32   `json:"sl,omitempty"`
	Jobs       []string `json:"j,omitempty"`
	IconIdx    int32    `json:"ic"`
	Frame      int32    `json:"f,omitempty"`
	Explain    string   `json:"x,omitempty"`
	Detail     string   `json:"d,omitempty"`
	Flavor     string   `json:"fl,omitempty"`
}

type cacheFile struct {
	Version  int               `json:"version"`
	Checksum string            `json:"checksum"`
	Images   []string          `json:"images"`
	Labels   map[string]string `json:"labels"`
	Items    []itemRow         `json:"items"`
}

type progressFunc func(stage string, done, total int, label string)

type localResources struct {
	mu       sync.Mutex
	ensure   sync.Mutex // 串行化 Ensure
	dir      string
	state    resourceState
	stateTx  string
	progress float64

	items    []itemRow
	byID     map[uint32]int
	images   []string
	labels   map[string]string
	checksum string
	buildErr string

	iconCache  *npkicon.Cache
	imagePacks string
	cacheDir   string
	npkMu      sync.Mutex

	onProgress progressFunc
}

func newLocalResources() *localResources {
	return &localResources{state: resIdle, stateTx: "尚未配置客户端目录", labels: map[string]string{}}
}

func (r *localResources) SetProgress(fn progressFunc) { r.onProgress = fn }

func (r *localResources) emit(stage string, done, total int, label string) {
	if fn := r.onProgress; fn != nil {
		fn(stage, done, total, label)
	}
}

func (r *localResources) setState(s resourceState, text string, progress float64) {
	r.mu.Lock()
	r.state, r.stateTx, r.progress = s, text, progress
	r.mu.Unlock()
}

type resourceStatusInfo struct {
	State     string  `json:"state"`
	Text      string  `json:"text"`
	Progress  float64 `json:"progress"`
	Count     int     `json:"count"`
	Checksum  string  `json:"checksum"`
	Error     string  `json:"error"`
	ClientDir string  `json:"client_dir"`
}

func (r *localResources) Status() resourceStatusInfo {
	r.mu.Lock()
	defer r.mu.Unlock()
	info := resourceStatusInfo{
		State:     string(r.state),
		Text:      r.stateTx,
		Progress:  r.progress,
		Count:     len(r.items),
		Checksum:  r.checksum,
		Error:     r.buildErr,
		ClientDir: r.dir,
	}
	return info
}

func (r *localResources) Label(key string) string {
	r.mu.Lock()
	defer r.mu.Unlock()
	return r.labels[key]
}

// SetDir 记录客户端目录（调用方保证已通过 validateClientDir）。
func (r *localResources) SetDir(dir string) error {
	if !r.ensure.TryLock() {
		return errors.New("资源正在准备，请完成后再切换目录")
	}
	defer r.ensure.Unlock()
	r.mu.Lock()
	defer r.mu.Unlock()
	r.dir, r.imagePacks = dir, filepath.Join(dir, "ImagePacks2")
	r.iconCache = nil
	r.items, r.byID, r.images = nil, nil, nil
	r.labels = map[string]string{}
	r.checksum, r.cacheDir, r.buildErr = "", "", ""
	r.state, r.stateTx, r.progress = resPreparing, "准备读取客户端资源…", 0
	return nil
}

func (r *localResources) EnsureAsync() {
	if !r.ensure.TryLock() {
		return
	}
	go func() { defer r.ensure.Unlock(); r.Ensure() }()
}

func (r *localResources) Ensure() {
	r.mu.Lock()
	dir := r.dir
	r.mu.Unlock()
	if dir == "" {
		r.setState(resIdle, "尚未配置客户端目录", 0)
		return
	}
	r.setState(resPreparing, "正在校验客户端文件…", 0.02)
	if err := validateClientDir(dir); err != nil {
		r.fail(err.Error())
		return
	}
	fp, err := clientFingerprint(dir)
	if err != nil {
		r.fail("读取客户端文件信息失败: " + err.Error())
		return
	}
	r.mu.Lock()
	r.cacheDir = filepath.Join(cacheRoot(), "indexes-v2", fp)
	r.mu.Unlock()
	marker := filepath.Join(r.cacheDir, "complete.json")
	if _, err := os.Stat(marker); err == nil {
		r.emit("load", 0, 1, "正在读取本地缓存…")
		r.setState(resPreparing, "正在读取缓存索引…", 0.1)
		if err := r.loadCache(); err == nil {
			r.setState(resReady, fmt.Sprintf("本地资源就绪（缓存，%d 件物品）", len(r.items)), 1)
			r.emit("ready", 1, 1, "")
			return
		} else {
			diag("缓存加载失败，回退现场构建: %v", err)
		}
	}
	r.setState(resPreparing, "正在打开本地 PVF…", 0.05)
	r.emit("open", 0, 1, "正在打开本地 PVF…")
	a, err := openLocalArchive(dir)
	if err != nil {
		r.fail("打开 PVF 失败: " + err.Error())
		return
	}
	r.setState(resPreparing, "正在构建物品索引（首次约需几分钟）…", 0.08)
	if err := r.build(a); err != nil {
		r.fail("构建索引失败: " + err.Error())
		return
	}
	r.setState(resReady, fmt.Sprintf("本地资源就绪（%d 件物品）", len(r.items)), 1)
	r.emit("ready", 1, 1, "")
}

func (r *localResources) fail(text string) {
	r.mu.Lock()
	r.state, r.stateTx, r.buildErr = resFailed, text, text
	r.mu.Unlock()
	r.emit("error", 0, 1, text)
	diag("本地资源失败: %s", text)
}

func cacheRoot() string {
	base, err := os.UserCacheDir()
	if err != nil || base == "" {
		base = os.TempDir()
	}
	return filepath.Join(base, "DFO115US-GMLocal")
}

// clientFingerprint 依据客户端关键文件的 stat 信息生成缓存指纹。
func clientFingerprint(dir string) (string, error) {
	h := sha256.New()
	absolute, err := filepath.Abs(dir)
	if err != nil {
		return "", err
	}
	fmt.Fprint(h, "gmlocal-v2|", filepath.Clean(absolute), "|")
	for _, name := range []string{"Script.pvf", "DFO.exe", "sk.dat"} {
		st, err := os.Stat(filepath.Join(dir, name))
		if err != nil {
			return "", err
		}
		fmt.Fprintf(h, "%s|%d|%d|", name, st.Size(), st.ModTime().UnixNano())
	}
	dict := filepath.Join(dir, ".launcher-mods", "localization", "zh-CN.dloc")
	if data, err := os.ReadFile(dict); err == nil {
		sum := sha256.Sum256(data)
		fmt.Fprintf(h, "dict:%x|", sum)
	} else if !os.IsNotExist(err) {
		return "", err
	}
	packs := filepath.Join(dir, "ImagePacks2")
	err = filepath.WalkDir(packs, func(path string, d fs.DirEntry, err error) error {
		if err != nil {
			if os.IsNotExist(err) && path == packs {
				return nil
			}
			return err
		}
		if !d.IsDir() && strings.EqualFold(filepath.Ext(d.Name()), ".npk") {
			info, err := d.Info()
			if err != nil {
				return err
			}
			rel, _ := filepath.Rel(packs, path)
			fmt.Fprintf(h, "npk:%s|%d|%d|", rel, info.Size(), info.ModTime().UnixNano())
		}
		return nil
	})
	if err != nil {
		return "", err
	}
	return fmt.Sprintf("%x", h.Sum(nil))[:24], nil
}

func openLocalArchive(dir string) (*pvf.Archive, error) {
	pvfPath := filepath.Join(dir, "Script.pvf")
	a, err := pvf.LoadClientArchive(pvf.Options{Path: pvfPath, MaxBytes: 2 << 30, CompactIndex: true},
		filepath.Join(dir, "DFO.exe"), filepath.Join(dir, "sk.dat"))
	if err != nil {
		return nil, err
	}
	a.LimitCache(64 << 20)
	dict := filepath.Join(dir, ".launcher-mods", "localization", "zh-CN.dloc")
	if _, err := os.Stat(dict); err == nil {
		if lerr := a.LoadLocalization(dict, pvfPath); lerr != nil {
			diag("汉化词典加载失败（使用原始文本）: %v", lerr)
		}
	}
	return a, nil
}

// ---------------------------------------------------------------------------
// 构建
// ---------------------------------------------------------------------------

var sectionLabels = []string{
	"[name]", "[icon]", "[equipment type]", "[minimum level]", "[usable job]",
	"[rarity]", "[basic explain]", "[detail explain]", "[flavor text]",
}

func (r *localResources) build(a *pvf.Archive) error {
	defer debug.SetGCPercent(debug.SetGCPercent(30))

	r.emit("build", 0, 1, "解析物品列表…")
	idx, err := catalog.ImportItemIndex(a)
	if err != nil {
		return fmt.Errorf("解析物品索引: %w", err)
	}
	ids := make([]uint32, 0, len(idx.Items))
	for id := range idx.Items {
		ids = append(ids, id)
	}
	sort.Slice(ids, func(i, j int) bool { return ids[i] < ids[j] })
	paths := make([]string, len(ids))
	for n, id := range ids {
		paths[n] = idx.Items[id].Path
	}

	r.emit("build", 0, 1, "读取名称表…")
	names := map[string]string{}
	for _, t := range clientNameTables {
		readStringsInto(a, t, names)
	}
	labels := map[string]string{}
	for k, v := range names {
		if strings.HasPrefix(k, "growtype_name_") || strings.HasPrefix(k, "common_rarity_") {
			labels[k] = v
		}
	}

	dom := newDomainResolver(a)
	reader := pvf.NewSectionReader(a, sectionLabels...)

	total := len(ids)
	images := []string{""}
	imageIdx := map[string]int32{"": 0}
	rows := make([]itemRow, total)
	endBulk := a.BeginBulkRead()
	order := a.ReadOrder(paths)
	checksum := a.Snapshot().Checksum
	r.mu.Lock()
	r.checksum = checksum
	r.mu.Unlock()

	lastEmit := 0
	for n, pos := range order {
		id := ids[pos]
		entry := idx.Items[id]
		row := itemRow{ID: id, Kind: entry.Kind, Path: entry.Path, IconIdx: 0}
		if tokens, err := reader.Tokens(entry.Path); err == nil {
			r.fillRow(&row, entry, groupSections(tokens), names, dom, &images, imageIdx)
		}
		if !usableName(row.Name) {
			if v := names["name_"+strconv.FormatUint(uint64(id), 10)]; usableName(v) {
				row.Name = v
			} else {
				row.Name = fmt.Sprintf("名称缺失（%d）", id)
			}
		}
		rows[pos] = row
		if n-lastEmit >= 5000 || n == total-1 {
			lastEmit = n
			pct := float64(n+1) / float64(total)
			label := fmt.Sprintf("解析物品 %d / %d", n+1, total)
			r.setState(resPreparing, label, 0.1+pct*0.85)
			r.emit("build", n+1, total, label)
			runtime.Gosched()
		}
	}
	endBulk()

	r.emit("build", total, total, "写入缓存…")
	if err := r.writeCache(&cacheFile{
		Version: 1, Checksum: checksum, Images: images, Labels: labels, Items: rows,
	}); err != nil {
		diag("缓存写入失败（不影响本次使用）: %v", err)
	}

	r.mu.Lock()
	r.items, r.images, r.labels = rows, images, labels
	r.byID = make(map[uint32]int, len(rows))
	for i := range rows {
		r.byID[rows[i].ID] = i
	}
	r.mu.Unlock()
	return nil
}

func (r *localResources) fillRow(row *itemRow, entry catalog.ItemIndexEntry, secs map[string][]pvf.Token,
	names map[string]string, dom *domainResolver, images *[]string, imageIdx map[string]int32) {
	if toks := secs["[name]"]; len(toks) > 0 {
		row.Name = dom.textOf(toks, names)
	}
	if toks := secs["[rarity]"]; len(toks) > 0 {
		if v, ok := firstInt(toks); ok {
			row.Rarity, row.HasRarity = v, true
		}
	}
	if toks := secs["[icon]"]; len(toks) > 0 {
		if p := firstText(toks); p != "" {
			np := npkicon.Normalize(p)
			if v, ok := imageIdx[np]; ok {
				row.IconIdx = v
			} else {
				v := int32(len(*images))
				*images = append(*images, np)
				imageIdx[np] = v
				row.IconIdx = v
			}
		}
		if v, ok := firstInt(toks); ok {
			row.Frame = v
		}
	}
	row.Explain = dom.joined(secs["[basic explain]"])
	row.Detail = dom.joined(secs["[detail explain]"])
	row.Flavor = dom.joined(secs["[flavor text]"])

	switch entry.Kind {
	case "equipment":
		cell := firstText(secs["[equipment type]"])
		slot, group := slotOfEquipmentCell(cell)
		row.Slot, row.Group = slot, group
		row.Type, row.TypeLabel, row.TypeKey = cell, slot, typeEquipment
		if lv, ok := firstInt(secs["[minimum level]"]); ok {
			row.Level = lv
		}
		row.Jobs = jobCells(secs["[usable job]"])
	default:
		row.Type = entry.StackableType
		row.TypeKey, _ = classifyStackable(entry.StackableType)
		row.TypeLabel = stackableDisplayLabel(entry.StackableType)
		row.StackLimit = entry.StackLimit
	}
}

func groupSections(tokens []pvf.Token) map[string][]pvf.Token {
	secs := map[string][]pvf.Token{}
	cur := ""
	for _, t := range tokens {
		if t.Type == 3 && strings.HasPrefix(t.Text, "[") {
			cur = t.Text
			continue
		}
		if cur != "" {
			secs[cur] = append(secs[cur], t)
		}
	}
	return secs
}

func firstText(toks []pvf.Token) string {
	for _, t := range toks {
		if t.Text != "" {
			return t.Text
		}
	}
	return ""
}

func firstInt(toks []pvf.Token) (int32, bool) {
	for _, t := range toks {
		if t.Type == 0 {
			return t.Value, true
		}
	}
	return 0, false
}

func jobCells(toks []pvf.Token) []string {
	var jobs []string
	for _, t := range toks {
		if t.Type != 6 || t.Text == "" {
			continue
		}
		cell := strings.TrimSuffix(strings.TrimPrefix(strings.TrimSpace(t.Text), "["), "]")
		if cell == "" || strings.EqualFold(cell, "all") || strings.HasPrefix(cell, "all ") {
			return nil
		}
		jobs = append(jobs, cell)
	}
	return jobs
}

func usableName(s string) bool {
	s = strings.TrimSpace(s)
	if s == "" {
		return false
	}
	if strings.ContainsRune(s, '\ufffd') {
		return false
	}
	if s == "??" || s == "?" || s == "-" {
		return false
	}
	low := strings.ToLower(s)
	for _, ext := range []string{".equ", ".stk", ".cos", ".amp"} {
		if strings.HasSuffix(low, ext) {
			return false
		}
	}
	return true
}

// readStringsInto 解析 key>value 格式的 .uv.str 文本表。
func readStringsInto(a *pvf.Archive, table string, out map[string]string) {
	text, err := a.ReadText(table)
	if err != nil {
		return
	}
	for _, line := range strings.Split(text, "\n") {
		line = strings.TrimSpace(line)
		i := strings.Index(line, ">")
		if i <= 0 {
			continue
		}
		key := strings.TrimSpace(line[:i])
		val := strings.TrimSpace(line[i+1:])
		if key != "" {
			out[key] = val
		}
	}
}

// domainResolver 解析 <domain::key> 引用（n_string.lst 域表）。
type domainResolver struct {
	a        *pvf.Archive
	paths    map[int]string
	tables   map[int]map[string]string
	fallback map[string]string // name_<id> 表
}

func newDomainResolver(a *pvf.Archive) *domainResolver {
	d := &domainResolver{a: a, paths: map[int]string{}, tables: map[int]map[string]string{}}
	if toks, err := a.Tokens("list/n_string.lst"); err == nil {
		pending := -1
		for _, t := range toks {
			switch t.Type {
			case 0:
				pending = int(t.Value)
			case 6:
				if pending >= 0 && t.Text != "" {
					d.paths[pending] = t.Text
					pending = -1
				}
			}
		}
	}
	return d
}

func (d *domainResolver) table(domain int) map[string]string {
	if t, ok := d.tables[domain]; ok {
		return t
	}
	t := map[string]string{}
	if p, ok := d.paths[domain]; ok {
		readStringsInto(d.a, p, t)
	}
	d.tables[domain] = t
	return t
}

func (d *domainResolver) resolve(ref string) string {
	ref = strings.TrimSpace(ref)
	ref = strings.TrimPrefix(ref, "<")
	ref = strings.TrimSuffix(ref, ">")
	i := strings.Index(ref, "::")
	if i < 0 {
		return ""
	}
	domain, err := strconv.Atoi(strings.TrimSpace(ref[:i]))
	if err != nil {
		return ""
	}
	return d.table(domain)[strings.TrimSpace(ref[i+2:])]
}

func (d *domainResolver) textOf(toks []pvf.Token, names map[string]string) string {
	for _, t := range toks {
		if t.Type == 8 && t.Reference != "" {
			if v := d.resolve(t.Reference); usableName(v) {
				return v
			}
		}
	}
	if s := firstText(toks); usableName(s) {
		return s
	}
	return ""
}

func (d *domainResolver) joined(toks []pvf.Token) string {
	if len(toks) == 0 {
		return ""
	}
	var parts []string
	for _, t := range toks {
		switch t.Type {
		case 8:
			if t.Reference != "" {
				if v := d.resolve(t.Reference); v != "" {
					parts = append(parts, v)
				}
			}
		case 6:
			if t.Text != "" {
				parts = append(parts, t.Text)
			}
		}
	}
	return strings.Join(parts, "\n")
}

// ---------------------------------------------------------------------------
// 缓存读写
// ---------------------------------------------------------------------------

func (r *localResources) writeCache(cf *cacheFile) error {
	if err := os.MkdirAll(r.cacheDir, 0o755); err != nil {
		return err
	}
	tmp := filepath.Join(r.cacheDir, "index.json.tmp")
	f, err := os.Create(tmp)
	if err != nil {
		return err
	}
	w := bufio.NewWriterSize(f, 1<<20)
	enc := json.NewEncoder(w)
	enc.SetEscapeHTML(false)
	if err := enc.Encode(cf); err != nil {
		f.Close()
		return err
	}
	if err := w.Flush(); err != nil {
		f.Close()
		return err
	}
	if err := f.Close(); err != nil {
		return err
	}
	final := filepath.Join(r.cacheDir, "index.json")
	if err := os.Rename(tmp, final); err != nil {
		return err
	}
	return os.WriteFile(filepath.Join(r.cacheDir, "complete.json"),
		[]byte(fmt.Sprintf(`{"built":true,"count":%d}`, len(cf.Items))), 0o644)
}

func (r *localResources) loadCache() error {
	f, err := os.Open(filepath.Join(r.cacheDir, "index.json"))
	if err != nil {
		return err
	}
	defer f.Close()
	defer debug.SetGCPercent(debug.SetGCPercent(50))
	debug.SetGCPercent(30)
	var cf cacheFile
	if err := json.NewDecoder(bufio.NewReaderSize(f, 1<<20)).Decode(&cf); err != nil {
		return err
	}
	if cf.Version != 1 || len(cf.Items) == 0 {
		return errors.New("缓存版本不匹配或为空")
	}
	byID := make(map[uint32]int, len(cf.Items))
	for i := range cf.Items {
		byID[cf.Items[i].ID] = i
	}
	r.mu.Lock()
	r.items, r.images, r.labels, r.checksum = cf.Items, cf.Images, cf.Labels, cf.Checksum
	r.byID = byID
	r.mu.Unlock()
	return nil
}

// Invalidate 清空缓存目录（设置面板的“重建索引”）。
func (r *localResources) Invalidate() error {
	if !r.ensure.TryLock() {
		return errors.New("资源正在准备，请完成后再重建")
	}
	r.mu.Lock()
	dir, cache := r.dir, r.cacheDir
	r.mu.Unlock()
	if dir == "" {
		r.ensure.Unlock()
		return errors.New("尚未配置客户端目录")
	}
	if cache != "" {
		if err := removeIndexCache(filepath.Join(cacheRoot(), "indexes-v2"), cache); err != nil {
			r.ensure.Unlock()
			return err
		}
	}
	r.mu.Lock()
	r.items, r.byID, r.images = nil, nil, nil
	r.labels = map[string]string{}
	r.iconCache = nil
	r.checksum, r.buildErr = "", ""
	r.state, r.stateTx, r.progress = resPreparing, "正在重建索引…", 0
	r.mu.Unlock()
	go func() { defer r.ensure.Unlock(); r.Ensure() }()
	return nil
}

// Only the current fingerprint directory under indexes-v2 may be removed.
// Never traverse WebView2, another client cache, or a junction/symlink.
func removeIndexCache(root, target string) error {
	rootAbs, err := filepath.Abs(root)
	if err != nil {
		return err
	}
	targetAbs, err := filepath.Abs(target)
	if err != nil {
		return err
	}
	if filepath.Dir(targetAbs) != rootAbs || !cacheFingerprintName(filepath.Base(targetAbs)) {
		return errors.New("缓存目录超出允许范围")
	}
	for _, path := range []string{filepath.Dir(rootAbs), rootAbs, targetAbs} {
		info, err := os.Lstat(path)
		if os.IsNotExist(err) {
			continue
		}
		if err != nil {
			return err
		}
		if info.Mode()&os.ModeSymlink != 0 {
			return errors.New("拒绝清理链接缓存目录")
		}
	}
	return os.RemoveAll(targetAbs)
}

func cacheFingerprintName(name string) bool {
	if len(name) != 24 {
		return false
	}
	for _, c := range name {
		if !(c >= '0' && c <= '9' || c >= 'a' && c <= 'f') {
			return false
		}
	}
	return true
}

// ---------------------------------------------------------------------------
// 检索
// ---------------------------------------------------------------------------

type searchFilter struct {
	Q        string `json:"q"`
	Type     string `json:"type"`
	Slot     string `json:"slot"`
	LevelMin int    `json:"level_min"`
	LevelMax int    `json:"level_max"`
	Rarity   *int   `json:"rarity"`
	Limit    int    `json:"limit"`
	Offset   int    `json:"offset"`
}

type searchResult struct {
	Total int       `json:"total"`
	Items []itemRow `json:"items"`
}

func (r *localResources) Search(f searchFilter) searchResult {
	r.mu.Lock()
	defer r.mu.Unlock()
	limit := f.Limit
	if limit <= 0 || limit > 500 {
		limit = 60
	}
	if f.Offset < 0 {
		f.Offset = 0
	}
	q := strings.TrimSpace(f.Q)
	blank := q == "" && f.Type == "" && f.Slot == "" && f.LevelMin <= 0 && f.LevelMax <= 0 && f.Rarity == nil
	digits := q != "" && allDigits(q)

	out := searchResult{}
	skipped := 0
	for i := range r.items {
		it := &r.items[i]
		if blank {
			// 默认视图：只列低级装备，避免一次倾倒全量
			if it.Kind != "equipment" || it.Level > 10 {
				continue
			}
		}
		if !matchFilter(it, f, q, digits) {
			continue
		}
		if skipped < f.Offset {
			skipped++
			continue
		}
		if len(out.Items) < limit {
			out.Items = append(out.Items, *it)
		}
		out.Total++
		if len(out.Items) >= limit && out.Total > f.Offset+limit {
			// 只需知道总数是否超出，可以提前停止
			break
		}
	}
	return out
}

func allDigits(s string) bool {
	for _, c := range s {
		if c < '0' || c > '9' {
			return false
		}
	}
	return true
}

func matchFilter(it *itemRow, f searchFilter, q string, digits bool) bool {
	if f.Type != "" && it.TypeKey != f.Type {
		return false
	}
	if f.Slot != "" && it.Slot != f.Slot {
		return false
	}
	if f.LevelMin > 0 && it.Level < int32(f.LevelMin) {
		return false
	}
	if f.LevelMax > 0 && it.Level > int32(f.LevelMax) {
		return false
	}
	if f.Rarity != nil {
		if !it.HasRarity || it.Rarity != int32(*f.Rarity) {
			return false
		}
	}
	if q == "" {
		return true
	}
	if digits {
		return strings.HasPrefix(strconv.FormatUint(uint64(it.ID), 10), q)
	}
	if strings.HasPrefix(it.Name, q) {
		return true
	}
	return strings.Contains(it.Name, q)
}

type countEntry struct {
	Key   string `json:"key"`
	Label string `json:"label"`
	Count int    `json:"count"`
}

type filterInfo struct {
	Total      int          `json:"total"`
	Source     string       `json:"source"`
	Checksum   string       `json:"checksum"`
	Types      []countEntry `json:"types"`
	Slots      []countEntry `json:"slots"`
	Rarities   []countEntry `json:"rarities"`
	LevelBands []struct {
		Key   string `json:"key"`
		Label string `json:"label"`
		Min   int    `json:"min"`
		Max   int    `json:"max"`
	} `json:"level_bands"`
}

func (r *localResources) Filters() filterInfo {
	r.mu.Lock()
	defer r.mu.Unlock()
	info := filterInfo{
		Total:    len(r.items),
		Checksum: r.checksum,
		LevelBands: func() (out []struct {
			Key   string `json:"key"`
			Label string `json:"label"`
			Min   int    `json:"min"`
			Max   int    `json:"max"`
		}) {
			for _, b := range levelBands {
				out = append(out, struct {
					Key   string `json:"key"`
					Label string `json:"label"`
					Min   int    `json:"min"`
					Max   int    `json:"max"`
				}{b.Key, b.Label, b.Min, b.Max})
			}
			return out
		}(),
	}
	typeCounts := map[string]int{}
	slotCounts := map[string]int{}
	rarityCounts := map[int32]int{}
	for i := range r.items {
		it := &r.items[i]
		if it.TypeKey != "" {
			typeCounts[it.TypeKey]++
		}
		if it.Slot != "" {
			slotCounts[it.Slot]++
		}
		if it.HasRarity {
			rarityCounts[it.Rarity]++
		}
	}
	for _, t := range orderedTypes {
		if c := typeCounts[t.Key]; c > 0 || t.Key == typeEquipment {
			info.Types = append(info.Types, countEntry{t.Key, t.Label, c})
		}
	}
	for _, s := range equipmentSlotOrder {
		if c := slotCounts[s]; c > 0 {
			info.Slots = append(info.Slots, countEntry{s, s, c})
		}
	}
	if c := slotCounts[slotAvatar]; c > 0 {
		info.Slots = append(info.Slots, countEntry{slotAvatar, slotAvatar, c})
	}
	if c := slotCounts[slotOther]; c > 0 {
		info.Slots = append(info.Slots, countEntry{slotOther, slotOther, c})
	}
	for v := int32(0); v < int32(len(defaultRarityLabels)); v++ {
		label := defaultRarityLabels[v]
		if s := r.labels["common_rarity_"+strconv.Itoa(int(v))]; s != "" {
			label = s
		}
		info.Rarities = append(info.Rarities, countEntry{strconv.Itoa(int(v)), label, rarityCounts[v]})
	}
	return info
}

// ---------------------------------------------------------------------------
// 图标与详情
// ---------------------------------------------------------------------------

func (r *localResources) row(id uint32) (itemRow, bool) {
	r.mu.Lock()
	defer r.mu.Unlock()
	if i, ok := r.byID[id]; ok {
		return r.items[i], true
	}
	return itemRow{}, false
}

func (r *localResources) Detail(id uint32) (map[string]any, error) {
	row, ok := r.row(id)
	if !ok {
		return nil, errors.New("物品不存在")
	}
	out := map[string]any{
		"id": row.ID, "kind": row.Kind, "name": row.Name, "path": row.Path,
		"type": row.Type, "type_key": row.TypeKey, "type_label": row.TypeLabel,
		"slot": row.Slot, "group": row.Group, "level": row.Level,
		"rarity": row.Rarity, "has_rarity": row.HasRarity,
		"stack_limit": row.StackLimit, "jobs": row.Jobs,
		"explain": row.Explain, "detail": row.Detail, "flavor": row.Flavor,
	}
	r.mu.Lock()
	if row.HasRarity {
		if s := r.labels["common_rarity_"+strconv.Itoa(int(row.Rarity))]; s != "" {
			out["rarity_label"] = s
		} else if int(row.Rarity) < len(defaultRarityLabels) {
			out["rarity_label"] = defaultRarityLabels[row.Rarity]
		}
	}
	if row.IconIdx >= 0 && int(row.IconIdx) < len(r.images) {
		out["icon"] = r.images[row.IconIdx]
		out["frame"] = row.Frame
	}
	r.mu.Unlock()
	return out, nil
}

// Icons 批量返回物品图标（base64 PNG）。
func (r *localResources) Icons(ids []uint32) map[string]string {
	out := map[string]string{}
	if !r.ensure.TryLock() {
		return out
	}
	defer r.ensure.Unlock()
	if len(ids) > 120 {
		ids = ids[:120]
	}
	r.mu.Lock()
	imagePacks := r.imagePacks
	cacheDir := r.cacheDir
	images := r.images
	r.mu.Unlock()
	if cacheDir == "" {
		return out
	}
	iconDir := filepath.Join(cacheDir, "icon-cache")
	_ = os.MkdirAll(iconDir, 0o755)

	r.npkMu.Lock()
	defer r.npkMu.Unlock()
	r.mu.Lock()
	cache := r.iconCache
	r.mu.Unlock()
	if cache == nil && imagePacks != "" {
		if _, err := os.Stat(imagePacks); err == nil {
			cache = npkicon.NewCache(imagePacks)
			r.mu.Lock()
			if r.iconCache == nil {
				r.iconCache = cache
			} else {
				cache = r.iconCache
			}
			r.mu.Unlock()
		}
	}
	if cache == nil {
		return out
	}
	for _, id := range ids {
		if _, ok := out[strconv.FormatUint(uint64(id), 10)]; ok {
			continue
		}
		row, ok := r.row(id)
		if !ok || row.IconIdx <= 0 || int(row.IconIdx) >= len(images) {
			continue
		}
		key := strconv.FormatUint(uint64(id), 10)
		pngPath := filepath.Join(iconDir, key+".png")
		if b, err := os.ReadFile(pngPath); err == nil && len(b) > 0 {
			out[key] = base64.StdEncoding.EncodeToString(b)
			continue
		}
		png, err := cache.PNG(images[row.IconIdx], int(row.Frame))
		if err != nil || len(png) == 0 {
			continue
		}
		_ = os.WriteFile(pngPath, png, 0o644)
		out[key] = base64.StdEncoding.EncodeToString(png)
	}
	return out
}
