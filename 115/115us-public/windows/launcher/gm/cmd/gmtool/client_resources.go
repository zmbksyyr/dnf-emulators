package main

import (
	"crypto/sha256"
	"dfolauncher/gm/internal/servercompat/catalog/pvf"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"runtime"
	"runtime/debug"
	"strings"
	"sync"
	"time"
)

var clientArchiveCache struct {
	sync.Mutex
	path    string
	archive *pvf.Archive
	// Set once at startup, before any archive access. Cloud/launcher stay strict.
	optionalLocalization bool
	warning              string
}

func desktopResourceWarnings() []string {
	clientArchiveCache.Lock()
	defer clientArchiveCache.Unlock()
	if clientArchiveCache.warning == "" {
		return nil
	}
	return []string{clientArchiveCache.warning}
}

func localResourcePaths(p paths, dir string) paths {
	p.itemIndex = filepath.Join(dir, "items.index.json")
	p.namesClient = filepath.Join(dir, "names.client.json")
	p.equipmentSlots = filepath.Join(dir, "equipment.slots.json")
	p.equipmentJobs = filepath.Join(dir, "equipment.jobs.json")
	p.itemRarity = filepath.Join(dir, "item.rarity.json")
	p.itemDetail = filepath.Join(dir, "item.detail.json")
	p.itemText = filepath.Join(dir, "item.text.json")
	p.lazyDetails = true
	return p
}

// A deployed server owns data/Script.pvf and keeps derived resources under its
// runtime directory. Desktop resource bridges retain their isolated cache and
// optional localization semantics; a cache location alone must not enable them.
func gmResourceCacheBase(p paths) (string, error) {
	if p.resourceCache != "" {
		return p.resourceCache, nil
	}
	if p.root != "" && p.clientPVF != "" {
		serverPVF, err := filepath.Abs(filepath.Join(p.root, "data", "Script.pvf"))
		if err != nil {
			return "", err
		}
		clientPVF, err := filepath.Abs(p.clientPVF)
		if err != nil {
			return "", err
		}
		same := serverPVF == clientPVF
		if runtime.GOOS == "windows" {
			same = strings.EqualFold(serverPVF, clientPVF)
		}
		if same {
			return filepath.Join(filepath.Dir(filepath.Dir(serverPVF)), "runtime", "gm-resources"), nil
		}
	}
	cache, err := os.UserCacheDir()
	if err != nil {
		return "", err
	}
	return filepath.Join(cache, "DFO-115US-Launcher", "gm-resources"), nil
}

// 首次运行仅生成本机缓存；源客户端、游戏规则和玩家存档均只读。
// >>> [115US-MOD:gmtool-5051] 5051 GM后台
// skipIcons 为 true 时跳过「生成图标索引」步骤（网页端不需要物品图标，
// 省掉这条最耗时的链路；icon-map.json 缺失时图标接口本就自动降级）。
func prepareLocalResources(p paths, seedDir string, skipIcons bool) (paths, error) {
	// <<< [115US-MOD:gmtool-5051]
	fingerprint := sha256.New()
	fingerprint.Write([]byte("gm-client-cache-v5-pvf:" + p.clientPVF))
	if p.resourceCache != "" {
		fingerprint.Write([]byte(":desktop-optional-localization-v1:"))
	}
	// Desktop NPK replacements invalidate decoded icons and appearance caches.
	// Read metadata only; never write into the selected client directory.
	if p.resourceCache != "" {
		npkDir := filepath.Join(filepath.Dir(p.clientPVF), "ImagePacks2")
		entries, err := os.ReadDir(npkDir)
		if err != nil {
			return p, fmt.Errorf("读取NPK目录：%w", err)
		}
		for _, entry := range entries {
			if entry.IsDir() || !strings.EqualFold(filepath.Ext(entry.Name()), ".npk") {
				continue
			}
			info, err := entry.Info()
			if err != nil {
				return p, err
			}
			fmt.Fprintf(fingerprint, "\x00%s:%d:%d", strings.ToLower(entry.Name()), info.Size(), info.ModTime().UnixNano())
		}
	}
	inputs := []string{p.clientPVF, filepath.Join(filepath.Dir(p.clientPVF), "DFO.exe"), filepath.Join(filepath.Dir(p.clientPVF), "sk.dat")}
	dictionary := localizationPath(p.clientPVF)
	if _, err := os.Stat(dictionary); err == nil {
		inputs = append(inputs, dictionary)
	} else if !os.IsNotExist(err) {
		return p, fmt.Errorf("读取汉化词典状态：%w", err)
	}
	for _, name := range []string{"avatar.names.zh.json", "item.names.zh.json", "item.appendage.json"} {
		inputs = append(inputs, filepath.Join(seedDir, name))
	}
	for _, path := range inputs {
		fmt.Fprintf(os.Stderr, "GM_PROGRESS: 正在核对展示缓存资源：%s…\n", filepath.Base(path))
		f, err := os.Open(path)
		if err != nil {
			return p, fmt.Errorf("准备 GM 资源，缺少 %s：%w", filepath.Base(path), err)
		}
		fingerprint.Write([]byte(filepath.Base(path)))
		_, err = io.Copy(fingerprint, f)
		f.Close()
		if err != nil {
			return p, err
		}
	}
	base, err := gmResourceCacheBase(p)
	if err != nil {
		return p, err
	}
	fmt.Fprintf(os.Stderr, "GM_PROGRESS: 展示资源缓存目录：%s\n", base)
	dir := filepath.Join(base, hex.EncodeToString(fingerprint.Sum(nil)))
	ready := func() bool {
		b, e := os.ReadFile(filepath.Join(dir, "complete.json"))
		if e != nil {
			return false
		}
		var sizes map[string]int64
		if json.Unmarshal(b, &sizes) != nil || len(sizes) < 12 {
			return false
		}
		for name, size := range sizes {
			if filepath.Base(name) != name {
				return false
			}
			st, e := os.Stat(filepath.Join(dir, name))
			if e != nil || st.Size() != size {
				return false
			}
		}
		return true
	}
	if ready() {
		fmt.Fprintln(os.Stderr, "GM_PROGRESS: 当前资源展示缓存已命中，正在载入…")
		local := localResourcePaths(p, dir)
		// 映射升级放在初始化阶段，沿用启动器的资源准备超时与进度通道。
		// 普通图鉴/预览请求只有 35 秒，不能承担首次全职业扫描。
		if _, err := loadCurrentAvatarMap(local); err != nil {
			return p, fmt.Errorf("更新时装映射：%w", err)
		}
		if _, err := loadAvatarSets(local); err != nil {
			return p, fmt.Errorf("更新时装套装：%w", err)
		}
		return local, nil
	}
	// 全量导出短期对象较多，降低 GC 阈值以压低首次准备的内存峰值。
	previousGC := debug.SetGCPercent(30)
	defer debug.SetGCPercent(previousGC)
	if err = os.MkdirAll(base, 0700); err != nil {
		return p, fmt.Errorf("创建 GM 展示缓存目录 %s：%w", base, err)
	}
	stage, err := os.MkdirTemp(base, "prepare-")
	if err != nil {
		return p, fmt.Errorf("创建 GM 展示缓存临时目录 %s：%w", base, err)
	}
	defer os.RemoveAll(stage)
	local := localResourcePaths(p, stage)
	copyFile := func(src, dst string) error {
		in, e := os.Open(src)
		if e != nil {
			return e
		}
		defer in.Close()
		out, e := os.Create(dst)
		if e != nil {
			return e
		}
		_, e = io.Copy(out, in)
		closeErr := out.Close()
		if e != nil {
			return e
		}
		return closeErr
	}
	fmt.Fprintln(os.Stderr, "GM_PROGRESS: 首次准备：正在读取本地客户端资源…")
	a, err := openGMArchive(p.clientPVF)
	if err != nil {
		return p, err
	}
	endBulkRead := a.BeginBulkRead()
	defer endBulkRead()
	if err = buildCurrentItemIndex(local, a); err != nil {
		return p, fmt.Errorf("建立当前 PVF 物品展示索引：%w", err)
	}
	for _, name := range []string{"avatar.names.zh.json", "item.names.zh.json"} {
		b, e := os.ReadFile(filepath.Join(seedDir, name))
		if e != nil {
			return p, e
		}
		var t avatarNameTranslations
		if e = json.Unmarshal(b, &t); e != nil {
			return p, e
		}
		if t.CatalogSourceChecksum != a.Snapshot().Checksum {
			// 字典以完整原文为键，只有原文完全相同的条目才会被后续名称加载器采用。
			t.OriginalSourceChecksum = t.CatalogSourceChecksum
			t.CatalogSourceChecksum = a.Snapshot().Checksum
			b, _ = json.Marshal(t)
			fmt.Fprintln(os.Stderr, "中文修正字典按当前资源原文逐项匹配："+name)
		}
		if err = os.WriteFile(filepath.Join(stage, name), b, 0600); err != nil {
			return p, err
		}
	}
	if err = copyFile(filepath.Join(seedDir, "item.appendage.json"), filepath.Join(stage, "item.appendage.json")); err != nil {
		return p, err
	}
	// 导出函数沿用离线工具的进度输出，准备期间统一送到诊断管道，避免污染 RPC。
	stdout := os.Stdout
	os.Stdout = os.Stderr
	defer func() { os.Stdout = stdout }()
	steps := []struct {
		name string
		run  func() error
	}{
		{"生成中文名称", func() error { _, e := buildClientNames(p.clientPVF, local.namesClient); return e }},
		{"整理物品名称与说明", func() error {
			return buildItemDisplay(local, p.clientPVF, filepath.Join(stage, "item.names.source.json"), true)
		}},
		{"生成装备筛选与详情", func() error {
			return buildSlotMapFiles(local, p.clientPVF, local.equipmentSlots, local.equipmentJobs, local.itemRarity, local.itemDetail)
		}},
		// >>> [115US-MOD:avatar-closet] 时装衣橱
	}
	if !skipIcons {
		steps = append(steps, struct {
			name string
			run  func() error
		}{"生成图标索引", func() error { return buildIconMapFiles(local, p.clientPVF, filepath.Join(stage, "icon-map.json")) }})
	}
	steps = append(steps, []struct {
		name string
		run  func() error
	}{
		// <<< [115US-MOD:avatar-closet]
		{"生成时装目录", func() error { return buildAvatarCatalog(local, p.clientPVF, stage) }},
		{"生成时装图层索引", func() error {
			return buildAvatarMapFiles(local, p.clientPVF, filepath.Join(stage, "avatar.appearance.json"))
		}},
		{"生成时装套装关联", func() error { _, err := loadAvatarSets(local); return err }},
		{"生成任务说明", func() error {
			return buildQuestText(local, p.clientPVF, filepath.Join(stage, "quest.text.client.json"))
		}},
		// >>> [115US-MOD:gmtool-5051] 5051 GM后台
	}...)
	// <<< [115US-MOD:gmtool-5051]
	for i, step := range steps {
		started := time.Now()
		fmt.Fprintf(os.Stderr, "GM_PROGRESS: 首次准备 %d/%d：%s…\n", i+1, len(steps), step.name)
		if err = step.run(); err != nil {
			return p, fmt.Errorf("%s失败：%w", step.name, err)
		}
		fmt.Fprintf(os.Stderr, "GM_PROGRESS: 首次准备 %d/%d：%s完成，耗时 %s\n", i+1, len(steps), step.name, time.Since(started).Round(time.Second))
		runtime.GC()
	}
	sizes := map[string]int64{}
	entries, err := os.ReadDir(stage)
	if err != nil {
		return p, err
	}
	for _, entry := range entries {
		if entry.IsDir() {
			continue
		}
		st, e := entry.Info()
		if e != nil {
			return p, e
		}
		sizes[entry.Name()] = st.Size()
	}
	b, _ := json.Marshal(sizes)
	if err = os.WriteFile(filepath.Join(stage, "complete.json"), b, 0600); err != nil {
		return p, err
	}
	if ready() {
		return localResourcePaths(p, dir), nil
	}
	if _, e := os.Stat(dir); e == nil {
		if err = os.Rename(dir, stage+"-old"); err != nil {
			return p, err
		}
	}
	if err = os.Rename(stage, dir); err != nil {
		if ready() {
			return localResourcePaths(p, dir), nil
		}
		return p, err
	}
	return localResourcePaths(p, dir), nil
}

func (ix *ItemIndex) orderForArchive(a *pvf.Archive) {
	paths := make([]string, len(ix.items))
	for i, item := range ix.items {
		paths[i] = item.Path
	}
	items := make([]ItemEntry, len(ix.items))
	for i, position := range a.ReadOrder(paths) {
		items[i] = ix.items[position]
		ix.byID[items[i].ID] = i
	}
	ix.items = items
}

func itemTextFields(tokens []pvf.Token, tables map[string]map[string]string) map[string]string {
	fields := map[string]string{}
	for tag, key := range map[string]string{"[basic explain]": "b", "[detail explain]": "d", "[flavor text]": "f"} {
		var parts []string
		for _, t := range gmQuestCells(tokens, tag) {
			v := t.Text
			if t.Reference != "" {
				ref := strings.Trim(t.Reference, "<>")
				domain, _, _ := strings.Cut(ref, "::")
				v = tables[domain][nameKey(t.Reference)]
			}
			if v != "" {
				parts = append(parts, v)
			}
		}
		if len(parts) > 0 {
			fields[key] = strings.Join(parts, "\n")
		}
	}
	return fields
}

// >>> [115US-MOD:avatar-closet] 时装衣橱
type clientTableEntry struct {
	table map[string]string
	err   error
}

var clientTables = map[string]clientTableEntry{}

// <<< [115US-MOD:avatar-closet]
var clientTablesMu sync.Mutex

func clientStringTable(a *pvf.Archive, path string) (map[string]string, error) {
	clientTablesMu.Lock()
	defer clientTablesMu.Unlock()
	key := a.Snapshot().Checksum + ":" + path
	// >>> [115US-MOD:avatar-closet] 时装衣橱
	if entry, ok := clientTables[key]; ok {
		return entry.table, entry.err
	}
	// 读取失败同样进缓存：一张几十 MB 的坏表若每件物品都重新解压，首次准备永远跑不完。
	// <<< [115US-MOD:avatar-closet]
	table, err := avatarStringTable(a, path)
	// >>> [115US-MOD:avatar-closet] 时装衣橱
	clientTables[key] = clientTableEntry{table: table, err: err}
	// <<< [115US-MOD:avatar-closet]
	return table, err
}

// 一个 GM 进程复用同一只读归档，避免重复加载大型客户端资源。
func openGMArchive(path string) (*pvf.Archive, error) {
	path, err := filepath.Abs(path)
	if err != nil {
		return nil, err
	}
	clientArchiveCache.Lock()
	defer clientArchiveCache.Unlock()
	if clientArchiveCache.archive != nil && clientArchiveCache.path == path {
		return clientArchiveCache.archive, nil
	}
	previousGC := debug.SetGCPercent(30)
	defer debug.SetGCPercent(previousGC)
	a, err := pvf.LoadClientArchive(pvf.Options{Path: path, MaxBytes: 2 << 30, CompactIndex: true}, filepath.Join(filepath.Dir(path), "DFO.exe"), filepath.Join(filepath.Dir(path), "sk.dat"))
	if err != nil {
		return nil, fmt.Errorf("读取客户端 PVF：%w", err)
	}
	a.LimitCache(64 << 20)
	warning, err := loadGMArchiveLocalization(a, path, clientArchiveCache.optionalLocalization)
	if err != nil {
		return nil, err
	}
	if warning != "" {
		fmt.Fprintln(os.Stderr, warning)
	}
	debug.FreeOSMemory()
	clientArchiveCache.path, clientArchiveCache.archive = path, a
	clientArchiveCache.warning = warning
	return a, nil
}

func loadGMArchiveLocalization(a *pvf.Archive, path string, optional bool) (string, error) {
	dictionary := localizationPath(path)
	if !fileExistsForLocalization(dictionary) {
		return "", nil
	}
	if err := a.LoadLocalization(dictionary, path); err != nil {
		if !optional || !errors.Is(err, pvf.ErrLocalizationSourceMismatch) {
			return "", fmt.Errorf("读取 GM 汉化词典：%w", err)
		}
		// Hash rejection precedes any translations. Do not apply or rewrite it.
		return "本机汉化词典与当前 PVF 不匹配，已跳过该词典；继续读取原始资源，部分名称或说明可能显示原文。客户端文件未修改。", nil
	}
	return "", nil
}

func localizationPath(pvfPath string) string {
	return filepath.Join(filepath.Dir(pvfPath), ".launcher-mods", "localization", "zh-CN.dloc")
}

func fileExistsForLocalization(path string) bool {
	_, err := os.Stat(path)
	// 权限错误交给加载器返回，不能静默当成没有词典。
	return !os.IsNotExist(err)
}
