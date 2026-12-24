package modkit

// pvftree.go —— pvf 层的**目录树 → 片段清单**（业主 2026-10-07 口径）。
//
// 「PVF 层的加载应该是根据 pvf 层的目录结构加载解包文件，为 pvf 片段」：
// mod 包里的 `pvf/` 目录**就是**一棵 PVF 子树的镜像，**相对路径 = PVF 里的路径**，
// 每个文件是一个片段。所以清单不需要在 mod.json 里另列 —— 目录结构本身就是清单。
//
// 「并且需要用 mod 的 pvf 覆盖或着织入」：每个片段按**目标 PVF 的现况**判定
//
//	路径已存在 ⇒ 覆盖（只换这一条，不碰串池）
//	路径不存在 ⇒ 织入（新增路径 + 串池 + 文件记录 + chunk 追加）
//
// 判定必须读目标 PVF 现况，**不能靠 mod 自己声明** —— 声明会与现况漂移。
//
// 本文件只负责**判定与清点**（plan 阶段要逐片段列出覆盖/织入）；
// 片段文件到 5 字节单元的**编码**取决于方案 §9.4 的裁决（PVF 文本 / 原始单元字节），
// 不在本文件里猜。

import (
	"encoding/binary"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"sort"
	"strconv"
	"strings"
)

// pvfPackageFiles 从包成员里挑出 `pvf/` 下的**文件片段**，返回 (原始成员名, 相对 pvf/ 的子路径)。
//
// ⚠ 判"是不是目录"必须靠**前缀关系**，不能靠名字里有没有末尾斜杠：
//
//   - `Compress-Archive`（Windows 上作者最可能用的打包方式）会写入形如 `pvf\pvfmod\` 的
//     **目录条目**；
//   - 而 `Package.Members()` 给出的名字已经被 `cleanZipName` 归一 + `path.Clean` 过了，
//     **末尾斜杠早被吃掉** —— 光看名字根本分不出 `pvf/pvfmod` 是目录还是文件；
//   - 一旦把它当文件解出来，紧接着真实文件要建 `pvfmod\selfcheck\`，父路径已经是个文件，
//     于是 `mkdir ... : The system cannot find the path specified`（实测撞到）。
//
// 前缀关系是格式无关的稳妥判据：**任何被另一个成员当作路径前缀的名字，就是目录**。
// （Go 侧 `buildModZip` 不写目录条目，所以纯 Go 的样本发现不了这条路径。）
func pvfPackageFiles(pkg *Package) (members []string, subs []string, err error) {
	all, err := pkg.Members()
	if err != nil {
		return nil, nil, err
	}
	// 先收一遍 `pvf/` 下的候选子路径，顺手把"被当作前缀"的名字记成目录
	dirs := map[string]bool{}
	type cand struct{ rel, sub string }
	var cands []cand
	for _, rel := range all {
		clean := cleanZipName(rel)
		if len(clean) < 5 || !strings.EqualFold(clean[:4], "pvf/") {
			continue
		}
		sub := clean[4:]
		if sub == "" {
			continue
		}
		cands = append(cands, cand{rel, sub})
		for i := 0; i < len(sub); i++ {
			if sub[i] == '/' {
				dirs[sub[:i]] = true
			}
		}
	}
	for _, c := range cands {
		if dirs[c.sub] {
			continue // 它是别人路径上的目录，不是文件
		}
		// `*.fixups` 是**旁挂元数据**（见 pvfFixups），不是片段，不进片段表。
		if strings.HasSuffix(strings.ToLower(c.sub), ".fixups") || strings.HasSuffix(strings.ToLower(c.sub), ".datatype") {
			continue
		}
		members = append(members, c.rel)
		subs = append(subs, c.sub)
	}
	return members, subs, nil
}

// pvfFixups 读包内 `*.fixups` 旁挂元数据，键是它所属片段的相对路径。
//
// 为什么需要旁挂：单元里的字符串是一个 **magic**，而 magic 是**该归档自己串池里的直接偏移**。
// 从别的归档抄来的 magic 在本归档里越界（实测：GM 侧报 `invalid source index at cell 848432`），
// 所以必须知道"这个位置本来该是什么字符串"才能重新编码 —— 那个信息不在单元里，只能旁挂。
//
// 格式：`pvf/<PVF 路径>.fixups`，每行 `offset<TAB>文本`；offset 是 Cells 里
// 字符串单元 u32 的字节下标（= 单元起点 + 1）。
func pvfFixups(pkg *Package) (map[string][]PVFPoolFixup, error) {
	all, err := pkg.Members()
	if err != nil {
		return nil, err
	}
	out := map[string][]PVFPoolFixup{}
	for _, rel := range all {
		clean := cleanZipName(rel)
		if len(clean) < 5 || !strings.EqualFold(clean[:4], "pvf/") {
			continue
		}
		sub := clean[4:]
		if !strings.HasSuffix(strings.ToLower(sub), ".fixups") {
			continue
		}
		owner := pvfNormalizePath(sub[:len(sub)-len(".fixups")])
		if owner == "" {
			continue
		}
		rc, _, err := pkg.Open(rel)
		if err != nil {
			return nil, fmt.Errorf("读包内 %s 失败：%w", rel, err)
		}
		body, readErr := io.ReadAll(rc)
		rc.Close()
		if readErr != nil {
			return nil, fmt.Errorf("读包内 %s 失败：%w", rel, readErr)
		}
		var list []PVFPoolFixup
		for _, line := range strings.Split(string(body), "\n") {
			line = strings.TrimRight(line, "\r")
			if strings.TrimSpace(line) == "" {
				continue
			}
			parts := strings.SplitN(line, "\t", 2)
			if len(parts) != 2 {
				return nil, fmt.Errorf("%s：修正项格式应为 `offset<TAB>文本`（收到 %q）", rel, line)
			}
			off, err := strconv.Atoi(strings.TrimSpace(parts[0]))
			if err != nil {
				return nil, fmt.Errorf("%s：修正项偏移不是数字（%q）", rel, parts[0])
			}
			if parts[1] == "" {
				return nil, fmt.Errorf("%s：修正项文本为空（offset=%d）", rel, off)
			}
			list = append(list, PVFPoolFixup{Offset: off, Text: UnescapeFixupText(parts[1])})
		}
		if len(list) > 0 {
			out[owner] = list
		}
	}
	return out, nil
}

// ReadPVFEdits 把包内 `pvf/` 片段直接读成待落位单元（**不落盘**）。
//
// 为什么装载也走这里、而不是"先解成目录再读回来"：
//   - 片段本来就在包里，解盘再读回来是白做一趟 I/O；
//   - 更要紧的是**长路径风险** —— 暂存根 + PVF 路径（PVF 里存在
//     `contents/2022/110levelextensionsystem/…` 这种深路径）很容易顶到 MAX_PATH；
//   - 而 `ApplyPVFEdits` **自己就会判定**每条是覆盖还是织入（在文件表里找得到=覆盖，
//     找不到=织入），所以装载前**不需要**再解一次 471 MB 串池去预判。
func ReadPVFEdits(pkg *Package) ([]PVFEdit, error) {
	members, subs, err := pvfPackageFiles(pkg)
	if err != nil {
		return nil, err
	}
	fixups, err := pvfFixups(pkg)
	if err != nil {
		return nil, err
	}
	types, err := pvfDataTypes(pkg, subs)
	if err != nil {
		return nil, err
	}
	edits := make([]PVFEdit, 0, len(members))
	for i, rel := range members {
		rc, _, err := pkg.Open(rel)
		if err != nil {
			return nil, fmt.Errorf("读包内 %s 失败：%w", rel, err)
		}
		cells, readErr := io.ReadAll(rc)
		rc.Close()
		if readErr != nil {
			return nil, fmt.Errorf("读包内 %s 失败：%w", rel, readErr)
		}
		sub := subs[i]
		edits = append(edits, PVFEdit{
			Path:       sub,
			DataType:   types[pvfNormalizePath(sub)],
			Cells:      cells,
			PoolFixups: fixups[pvfNormalizePath(sub)],
		})
	}
	return edits, nil
}

// A .datatype sidecar holds the native entry type (1: cells, 3: UTF-16).
// Older trees omit it and keep type 1. Never infer the type from an extension.
func pvfDataTypes(pkg *Package, subs []string) (map[string]int, error) {
	owners := make(map[string]bool, len(subs))
	for _, sub := range subs {
		owners[pvfNormalizePath(sub)] = true
	}
	members, err := pkg.Members()
	if err != nil {
		return nil, err
	}
	result := map[string]int{}
	for _, rel := range members {
		clean := cleanZipName(rel)
		if len(clean) < 5 || !strings.EqualFold(clean[:4], "pvf/") || !strings.HasSuffix(strings.ToLower(clean), ".datatype") {
			continue
		}
		owner := pvfNormalizePath(clean[4 : len(clean)-len(".datatype")])
		if !owners[owner] {
			return nil, fmt.Errorf("%s: datatype has no owning fragment", rel)
		}
		if _, exists := result[owner]; exists {
			return nil, fmt.Errorf("%s: duplicate datatype", rel)
		}
		rc, size, err := pkg.Open(rel)
		if err != nil {
			return nil, err
		}
		body, readErr := io.ReadAll(io.LimitReader(rc, 33))
		rc.Close()
		if readErr != nil {
			return nil, readErr
		}
		typ, parseErr := strconv.Atoi(strings.TrimSpace(string(body)))
		if size > 32 || len(body) > 32 || parseErr != nil || (typ != 1 && typ != 3) {
			return nil, fmt.Errorf("%s: datatype must be 1 or 3", rel)
		}
		result[owner] = typ
	}
	return result, nil
}

// PVFMembers 列出包内 `pvf/` 下的片段（**不落盘**）。
//
// 计划阶段只需要"有哪些片段、各自多少字节"，再把它们与目标 PVF 对一遍 ——
// 落盘是不必要的副作用（而且 %TEMP% 在玩家机上可能不在同一个卷、可能被清理或很小）。
// 所以计划走这里；只有真正装载时才需要把片段解成目录（apply 侧）。
func PVFMembers(pkg *Package) ([]PVFFragment, error) {
	if pkg == nil {
		return nil, fmt.Errorf("包未打开")
	}
	members, subs, err := pvfPackageFiles(pkg)
	if err != nil {
		return nil, err
	}
	var frags []PVFFragment
	for i, rel := range members {
		sub := subs[i]
		_, size, err := pkg.HashOf(rel)
		if err != nil {
			return nil, fmt.Errorf("读包内 %s 的长度失败：%w", rel, err)
		}
		frags = append(frags, PVFFragment{
			PVFPath: pvfNormalizePath(sub),
			Rel:     sub,
			Size:    size,
		})
	}
	sort.Slice(frags, func(i, j int) bool { return frags[i].PVFPath < frags[j].PVFPath })
	return frags, nil
}

// ClassifyPVFFragments 给一批片段填上 `Exists`（在 target 里是否已存在 ⇒ 覆盖 / 织入）。
func ClassifyPVFFragments(target string, frags []PVFFragment) ([]PVFFragment, error) {
	want := make([]string, 0, len(frags))
	for _, f := range frags {
		want = append(want, f.PVFPath)
	}
	exists, err := pvfExistingPaths(target, want)
	if err != nil {
		return nil, err
	}
	for i := range frags {
		frags[i].Exists = exists[frags[i].PVFPath]
	}
	return frags, nil
}

// MaterializePVFTree 把包内 `pvf/` 子树解到磁盘目录 dst，返回落点与片段文件数。
//
// 为什么需要"解出来"这一步：`Package` 对 **zip** 只是压缩包（源按需 `Open`），
// 对**目录**才是真目录。而片段树要**按目录结构**遍历，所以 zip 形态必须先落成目录。
// 返回的相对路径以 `pvf/` 为根 —— 与目录形态的 `pvf/` 语义完全一致。
func MaterializePVFTree(pkg *Package, dst string) (string, int, error) {
	if pkg == nil {
		return "", 0, fmt.Errorf("包未打开")
	}
	members, subs, err := pvfPackageFiles(pkg)
	if err != nil {
		return "", 0, err
	}
	if err := os.MkdirAll(dst, 0o755); err != nil {
		return "", 0, err
	}
	count := 0
	for i, rel := range members {
		sub := subs[i]
		target := filepath.Join(dst, filepath.FromSlash(sub))
		if err := os.MkdirAll(filepath.Dir(target), 0o755); err != nil {
			return "", 0, err
		}
		rc, _, err := pkg.Open(rel)
		if err != nil {
			return "", 0, fmt.Errorf("读包内 %s 失败：%w", rel, err)
		}
		out, err := os.OpenFile(target, os.O_CREATE|os.O_TRUNC|os.O_WRONLY, 0o600)
		if err != nil {
			rc.Close()
			return "", 0, err
		}
		_, copyErr := io.Copy(out, rc)
		rc.Close()
		closeErr := out.Close()
		if copyErr != nil {
			return "", 0, copyErr
		}
		if closeErr != nil {
			return "", 0, closeErr
		}
		count++
	}
	return dst, count, nil
}

// PVFFragment 是 `pvf/` 树里的一个片段。
type PVFFragment struct {
	// PVFPath 是它在 PVF 里的路径（由相对路径得出，正斜杠、小写归一）。
	PVFPath string
	// Rel 是相对 `pvf/` 的路径（给 plan 显示用，保留作者写的大小写）。
	Rel string
	// Source 是片段文件在磁盘上的绝对路径。
	Source string
	// Size 是片段文件字节数。
	Size int64
	// Exists 为真表示目标 PVF 里**已经有**这个路径 ⇒ 本片段是**覆盖**；否则是**织入**。
	Exists bool
}

// Kind 返回 plan 里显示的动作名。
func (f PVFFragment) Kind() string {
	if f.Exists {
		return "覆盖"
	}
	return "织入"
}

// PlanPVFFragments 遍历 pvfDir 下的片段树，并对每个片段判定覆盖/织入。
//
// targetPVF 是目标内层归档（<root>/server/work/client-build/Script.inner.pvf）。
// 判定要读它的文件表与串池（真档约 129 MB + 串池解出 471 MB），所以这一步有实打实的开销：
// 见 pvftree_test.go 里的真档耗时记录。
func PlanPVFFragments(pvfDir, targetPVF string) ([]PVFFragment, error) {
	info, err := os.Stat(pvfDir)
	if err != nil {
		return nil, fmt.Errorf("pvf 片段目录不可用：%w", err)
	}
	if !info.IsDir() {
		return nil, fmt.Errorf("pvf 片段目录不是一个目录：%s", pvfDir)
	}
	var frags []PVFFragment
	err = filepath.WalkDir(pvfDir, func(p string, d os.DirEntry, err error) error {
		if err != nil {
			return err
		}
		if d.IsDir() {
			return nil
		}
		rel, err := filepath.Rel(pvfDir, p)
		if err != nil {
			return err
		}
		rel = filepath.ToSlash(rel)
		fi, err := d.Info()
		if err != nil {
			return err
		}
		frags = append(frags, PVFFragment{
			PVFPath: pvfNormalizePath(rel),
			Rel:     rel,
			Source:  p,
			Size:    fi.Size(),
		})
		return nil
	})
	if err != nil {
		return nil, err
	}
	sort.Slice(frags, func(i, j int) bool { return frags[i].PVFPath < frags[j].PVFPath })

	// 目标 PVF 里到底有没有这些路径。只有一个 PVF 读取器能回答：哈希流那套 32 位
	// 哈希算法未取证（方案 §0.1），所以只能走"文件表 + 串池"这条确定性路径。
	exists, err := pvfExistingPaths(targetPVF, func() []string {
		out := make([]string, 0, len(frags))
		for _, f := range frags {
			out = append(out, f.PVFPath)
		}
		return out
	}())
	if err != nil {
		return nil, err
	}
	for i := range frags {
		frags[i].Exists = exists[frags[i].PVFPath]
	}
	return frags, nil
}

// pvfExistingPaths 回答"want 里哪些路径在 target 里已存在"。
//
// 实现刻意不建 565 万条的完整映射（那要多花几百 MB）：只对 want 这个小集合做**早退扫描** ——
// 命中一个就从待查集合里删掉；全部命中就提前结束。**未命中的路径**必须扫完整个文件表
// 才能确定（这正是"织入"必须付的代价），无法回避。
func pvfExistingPaths(target string, want []string) (map[string]bool, error) {
	found := make(map[string]bool, len(want))
	pending := make(map[string]struct{}, len(want))
	for _, w := range want {
		if w != "" {
			pending[w] = struct{}{}
		}
	}
	if len(pending) == 0 {
		return found, nil
	}
	v, closeSrc, err := openPVFView(target)
	if err != nil {
		return nil, err
	}
	defer closeSrc()
	for i := 0; i < v.fileCount && len(pending) > 0; i++ {
		rec := v.table[i*pvfFileItemSize:]
		name := v.resolve(int(int32(binary.LittleEndian.Uint32(rec[0:4]))))
		dir := v.resolve(int(int32(binary.LittleEndian.Uint32(rec[4:8]))))
		p := dir
		if p != "" && name != "" {
			p += "/"
		}
		p = pvfNormalizePath(p + name)
		if p == "" {
			continue
		}
		if _, ok := pending[p]; ok {
			found[p] = true
			delete(pending, p)
		}
	}
	return found, nil
}

// DescribePVFFragments 把清单渲染成 plan 行（`覆盖 24 条 / 织入 3 条` 这种口径）。
func DescribePVFFragments(frags []PVFFragment) (lines []string, covered, woven int) {
	for _, f := range frags {
		if f.Exists {
			covered++
		} else {
			woven++
		}
		lines = append(lines, fmt.Sprintf("%s  %s  （%d 字节）", f.Kind(), f.Rel, f.Size))
	}
	lines = append(lines, fmt.Sprintf("合计：覆盖 %d 条 / 织入 %d 条", covered, woven))
	return lines, covered, woven
}
