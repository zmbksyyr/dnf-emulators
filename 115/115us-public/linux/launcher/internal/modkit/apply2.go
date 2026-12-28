package modkit

import (
	"bytes"
	"context"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"strings"
	"time"
)

// 本文件实现四层的**施工**：client / resource / pvf 三层，以及"回滚一条条目"。
// server 层在 install2.go（它要碰服务端模块与代码生成，单独一块）。

// ---------------------------------------------------------------------------
// client 层
// ---------------------------------------------------------------------------

func applyClientLayer(client string, m *Manifest2, opts *LayerOptions, res *LayerResult) ([]Entry, error) {
	var entries []Entry
	for i := range m.Layers.Client.Ops {
		op := &m.Layers.Client.Ops[i]
		switch op.Kind {
		case KindFileAdd:
			e, err := applyPackedFile(client, m, res, LayerClient, op.Target, op.Source, op.SHA256, false)
			if err != nil {
				return entries, err
			}
			if e != nil {
				entries = append(entries, *e)
				res.line("client：新增 %s", op.Target)
			} else {
				res.line("client：%s 已是目标内容，跳过", op.Target)
			}
		case KindFileRepl:
			e, err := applyPackedFile(client, m, res, LayerClient, op.Target, op.Source, op.SHA256, true)
			if err != nil {
				return entries, err
			}
			if e != nil {
				entries = append(entries, *e)
				res.line("client：替换 %s（原文件已备份）", op.Target)
			} else {
				res.line("client：%s 已是目标内容，跳过", op.Target)
			}
		case KindExePatch:
			e, err := applyBytePatches(client, m.ID, res, op.Target, op.SourceSHA256, op.Patches)
			if err != nil {
				return entries, err
			}
			entries = append(entries, *e)
			res.line("client：%s 施加 %d 处字节补丁", op.Target, len(op.Patches))
		default:
			return entries, fmt.Errorf("client 层未知 kind %q", op.Kind)
		}
	}
	return entries, nil
}

// applyPackedFile 处理 file.add / file.replace：内容全部来自包内。
//
// replace 语义：目标必须先存在且内容不同于目标内容 → 先备份、登记、原子写。
// add 语义：目标不存在 → 直接写；已存在且同内容 → 幂等跳过；已存在且不同 → 报错。
//
// wantSHA 是清单声明的包内哈希（可为空 = 不声明）。**声明不符不再拒绝**
// （业主 2026-10-06「去除 hash 校验」）：落位的永远是包内那份实际内容，
// 声称的哈希与实际不符只说明清单是旧的，不必让玩家装不上；这里如实记一条警告。
// 真正决定"该不该动这个文件"的是目标现场与包内内容的比较（下面的幂等/覆盖判定）。
func applyPackedFile(client string, m *Manifest2, res *LayerResult, layer, target, source, wantSHA string, replace bool) (*Entry, error) {
	if source == "" {
		return nil, fmt.Errorf("%s 层 %s：缺少包内 source", layer, target)
	}
	member := cleanLayerSource(layer, source)
	full := filepath.Join(client, filepath.FromSlash(target))

	orig, _, err := FileSHA256(full)
	if err != nil {
		return nil, err
	}
	exists := orig != ""

	pkg, err := OpenPackage(m.pkg, m.fromDir)
	if err != nil {
		return nil, err
	}
	defer pkg.Close()
	srcSHA, _, err := pkg.HashOf(member)
	if err != nil {
		return nil, fmt.Errorf("%s 层读取包内 %s 失败：%w", layer, member, err)
	}
	if wantSHA != "" && !strings.EqualFold(srcSHA, wantSHA) {
		res.warn("%s 层 %s 包内哈希与清单声明不符：实测 %s，清单声明 %s（按包内实际内容落位）",
			layer, member, short(srcSHA), short(wantSHA))
	}

	if !replace {
		switch {
		case !exists:
			// 继续写
		case strings.EqualFold(orig, srcSHA):
			return nil, nil // 幂等
		default:
			return nil, fmt.Errorf("%s 层 file.add 目标已存在且内容不同：%s（新增不允许覆盖，请改用 file.replace）", layer, target)
		}
	}
	if replace && !exists {
		return nil, fmt.Errorf("%s 层 file.replace 目标不存在：%s（新增请用 file.add）", layer, target)
	}
	if replace && strings.EqualFold(orig, srcSHA) {
		return nil, nil // 幂等
	}

	e := Entry{
		Kind:           kindForLayer(layer, replace),
		Target:         target,
		OriginalSHA256: orig, // "" 表示原本不存在 → 卸载时删除
		Note:           fmt.Sprintf("%s 层由 %s 提供", layer, m.ID),
	}
	if exists {
		backupRel := backupRel(m.ID, target)
		backupAbs := filepath.Join(StateRoot(client), filepath.FromSlash(backupRel))
		if err := copyFileAtomic(full, backupAbs); err != nil {
			return nil, fmt.Errorf("备份原文件失败：%w", err)
		}
		e.Backup = backupRel
	}
	// 先写注册表（日志先于现场），再动文件。
	if err := upsertLayerEntry(client, m.ID, e); err != nil {
		return nil, err
	}
	r, _, err := pkg.Open(member)
	if err != nil {
		return nil, err
	}
	defer r.Close()
	if err := os.MkdirAll(filepath.Dir(full), 0o755); err != nil {
		return nil, err
	}
	if err := writeFileAtomic(full, func(w io.Writer) error {
		_, err := io.Copy(w, r)
		return err
	}); err != nil {
		return nil, err
	}
	got, _, _ := FileSHA256(full)
	e.InstalledSHA256 = got
	if err := upsertLayerEntry(client, m.ID, e); err != nil {
		return nil, err
	}
	if err := verifyInstalledSHA(client, e); err != nil {
		return nil, err
	}
	return &e, nil
}

// kindForLayer 生成注册表里展示用的 kind 串。
func kindForLayer(layer string, replace bool) string {
	switch {
	case layer == LayerPVF:
		return "pvf.replace"
	case layer == LayerResource && replace:
		return ResKindArchiveReplace
	case layer == LayerResource:
		return ResKindArchiveAdd
	case replace:
		return KindFileRepl
	default:
		return KindFileAdd
	}
}

// verifyInstalledSHA 落盘后核对现场哈希等于登记值——"我们装的就是我们登记的"。
func verifyInstalledSHA(client string, e Entry) error {
	if e.InstalledSHA256 == "" {
		return nil
	}
	got, _, err := FileSHA256(filepath.Join(client, filepath.FromSlash(e.Target)))
	if err != nil {
		return err
	}
	if !strings.EqualFold(got, e.InstalledSHA256) {
		return fmt.Errorf("落盘校验失败：%s 现场 %s ≠ 登记 %s", e.Target, short(got), short(e.InstalledSHA256))
	}
	return nil
}

// applyBytePatches 实施 EXE 字节补丁：**逐字节 before 核验**（不再有整文件哈希门）。
//
// 业主 2026-10-06「去除 hash 校验」：sourceSHA 只是**可选的声明**。现场与声明不符时
// 不再拒绝，只记一条警告——理由是这个门挡住的从来不是"打错补丁"，而是"这个 EXE 我不认识"：
// 玩家换过客户端 EXE（汉化/重打包/官方小版本）就会一律被拒，而补丁是否落对位置，
// 由下面逐处 offset 的 before 字节比对**逐条**证明。声明相符/为空时一行提示都不写。
func applyBytePatches(client, modID string, res *LayerResult, target, sourceSHA string, patches []BytePatch) (*Entry, error) {
	full := filepath.Join(client, filepath.FromSlash(target))
	orig, _, err := FileSHA256(full)
	if err != nil {
		return nil, err
	}
	if orig == "" {
		return nil, fmt.Errorf("字节补丁目标不存在：%s", target)
	}
	data, err := os.ReadFile(full)
	if err != nil {
		return nil, err
	}
	if sourceSHA != "" && !strings.EqualFold(orig, sourceSHA) {
		res.warn("整文件哈希与清单声明不同：现场 %s ≠ 声明 %s（%s）——"+
			"不再拒绝，是否可打由下面逐处 before 字节校验决定", short(orig), short(sourceSHA), target)
	}
	for i, p := range patches {
		before, err := hex.DecodeString(p.Before)
		if err != nil {
			return nil, fmt.Errorf("补丁 #%d before 非法：%w", i+1, err)
		}
		after, err := hex.DecodeString(p.After)
		if err != nil {
			return nil, fmt.Errorf("补丁 #%d after 非法：%w", i+1, err)
		}
		if len(before) != len(after) {
			return nil, fmt.Errorf("补丁 #%d before/after 长度不一致（%d ≠ %d）", i+1, len(before), len(after))
		}
		if p.Offset < 0 || p.Offset+int64(len(before)) > int64(len(data)) {
			return nil, fmt.Errorf("补丁 #%d 偏移越界：%d+%d > %d", i+1, p.Offset, len(before), len(data))
		}
		got := data[p.Offset : p.Offset+int64(len(before))]
		if !bytes.Equal(got, before) {
			return nil, fmt.Errorf("补丁 #%d 现场字节不符：期望 %s，实测 %s（偏移 %d）",
				i+1, p.Before, hex.EncodeToString(got), p.Offset)
		}
	}
	e := Entry{
		Kind:           KindExePatch,
		Target:         target,
		OriginalSHA256: orig,
		Note:           "EXE 字节补丁（卸载=从备份整文件还原）",
	}
	backupRel := backupRel(modID, target)
	backupAbs := filepath.Join(StateRoot(client), filepath.FromSlash(backupRel))
	if err := copyFileAtomic(full, backupAbs); err != nil {
		return nil, fmt.Errorf("备份 EXE 失败：%w", err)
	}
	e.Backup = backupRel
	for _, p := range patches {
		before, _ := hex.DecodeString(p.Before)
		after, _ := hex.DecodeString(p.After)
		copy(data[p.Offset:p.Offset+int64(len(before))], after)
	}
	if err := os.WriteFile(full, data, 0o644); err != nil {
		return nil, err
	}
	got, _, _ := FileSHA256(full)
	e.InstalledSHA256 = got
	if err := upsertLayerEntry(client, modID, e); err != nil {
		return nil, err
	}
	return &e, nil
}

// ---------------------------------------------------------------------------
// resource 层
// ---------------------------------------------------------------------------

func applyResourceLayer(client string, m *Manifest2, opts *LayerOptions, res *LayerResult) ([]Entry, error) {
	var entries []Entry
	// **整层共用一张快照表**（不是每个 op 一张）：快照必须发生在"这个归档被**任何**动作
	// 改动之前"。放在 op 循环里就会漏掉"同一归档上多个 npk.entries 动作"——
	// 第二个动作会把"已改过第一个动作"的内容当原件备份，卸载照样只能还原到中间态。
	// 判据按归档去重，所以后面无论有多少个 op、多少个条目，都只快照一次。
	snapshots := map[string]*archiveBackup{}
	for i := range m.Layers.Resource.Ops {
		op := &m.Layers.Resource.Ops[i]
		switch op.Kind {
		case ResKindArchiveAdd, ResKindArchiveReplace:
			e, err := applyPackedFile(client, m, res, LayerResource, op.Target, op.Source, op.SHA256, op.Kind == ResKindArchiveReplace)
			if err != nil {
				return entries, err
			}
			if e != nil {
				entries = append(entries, *e)
				res.line("resource：%s %s", strings.TrimPrefix(op.Kind, "npk."), op.Target)
			} else {
				res.line("resource：%s 已是目标内容，跳过", op.Target)
			}
		case ResKindEntries:
			for _, e := range op.Entries {
				snap, err := snapshotArchiveOnce(client, m, e.Archive, snapshots, res)
				if err != nil {
					return entries, err
				}
				entry, err := applyNPKEntry(client, m, res, e, snap)
				if err != nil {
					return entries, err
				}
				entries = append(entries, *entry)
				res.line("resource：%s!%s 条目级覆盖", e.Archive, e.Entry)
			}
		case ResKindIndexRebuild:
			entry, err := runIndexRebuild(client, m, *op, opts, res)
			if err != nil {
				return entries, err
			}
			entries = append(entries, *entry)
		default:
			return entries, fmt.Errorf("resource 层未知 kind %q", op.Kind)
		}
	}
	return entries, nil
}

// archiveBackup 是一次安装里"某个归档在被改动之前"的原始状态。
type archiveBackup struct {
	origSHA string
	size    int64
	// entry 是**已经写进注册表**的那条还原记录（先写注册表再动现场）。
	entry Entry
}

// snapshotArchiveOnce 保证某个归档在本次安装里**只被整份快照一次**，并把还原记录写进注册表。
//
// # 为什么必须按归档去重
//
// 一个 npk.entries 动作可以列出同一归档的多个条目，applyResourceLayer 会逐条调用。
// 备份路径只由 mod id + 归档路径决定，所以逐条快照会**互相覆盖**：第二个条目备份到的
// 是"已经改过第一条"的内容。卸载于是只能还原到那个中间态，**原始字节永久丢失**。
//
// 2026-10-07 实测证据（aura 归档，3 条替换）：原版 1,295,623 字节；依次替换 3 条后
// 应为 1,297,980 → 1,496,342 → 1,494,576；而卸载后实测 **1,496,310**
// —— 正是"改过 2 条之后"的状态。同一次实测里，spite_interface 那种 22 个条目
// 落在一个归档的包，卸载会把归档还原成"改过 21 条之后"。
//
// 顺序沿用既有铁律「**先备份 + 先写注册表日志，再动现场**」：中断也能还原。
func snapshotArchiveOnce(client string, m *Manifest2, archive string,
	seen map[string]*archiveBackup, res *LayerResult) (*archiveBackup, error) {
	if b, ok := seen[archive]; ok {
		return b, nil
	}
	full := filepath.Join(client, filepath.FromSlash(archive))
	orig, size, err := FileSHA256(full)
	if err != nil {
		return nil, err
	}
	if orig == "" {
		return nil, fmt.Errorf("条目级覆盖的目标 NPK 不存在：%s", archive)
	}
	backupRel := backupRel(m.ID, archive)
	backupAbs := filepath.Join(StateRoot(client), filepath.FromSlash(backupRel))
	if err := copyFileAtomic(full, backupAbs); err != nil {
		return nil, fmt.Errorf("备份 NPK 失败：%w", err)
	}
	b := &archiveBackup{
		origSHA: orig,
		size:    size,
		entry: Entry{
			Kind:           ResKindEntries,
			Target:         archive,
			Backup:         backupRel,
			OriginalSHA256: orig,
			Note: fmt.Sprintf("条目级覆盖（原归档 %d 字节已整体备份；卸载=整文件还原）", size),
		},
	}
	if err := upsertLayerEntry(client, m.ID, b.entry); err != nil {
		return nil, err
	}
	seen[archive] = b
	res.line("resource：%s 已整份快照（%d 字节）作为条目级还原依据", archive, size)
	return b, nil
}

// applyNPKEntry 做**条目级**覆盖：只替换归档里指定 img 条目，归档其余内容逐字节保留。
//
// snap 是本归档在**任何条目被改动之前**的快照（由 snapshotArchiveOnce 保证只做一次）——
// 备份与注册表登记都在那里完成，本函数只负责替换与更新 InstalledSHA256。
//
// 条目声明的 size/sha256 是**可选**的前置声明（业主 2026-10-06「去除 hash 校验」）：
// 不符只记警告，落位的仍是包内那份实际内容；真正决定能不能动的是"这个 NPK 里有没有该条目"。
func applyNPKEntry(client string, m *Manifest2, res *LayerResult, e ResEntry, snap *archiveBackup) (*Entry, error) {
	full := filepath.Join(client, filepath.FromSlash(e.Archive))
	member := cleanLayerSource(LayerResource, e.Source)
	pkg, err := OpenPackage(m.pkg, m.fromDir)
	if err != nil {
		return nil, err
	}
	defer pkg.Close()
	src, _, err := pkg.Open(member)
	if err != nil {
		return nil, fmt.Errorf("读取包内条目 %s 失败：%w", member, err)
	}
	defer src.Close()
	img, err := io.ReadAll(src)
	if err != nil {
		return nil, err
	}
	if e.Size > 0 && int64(len(img)) != e.Size {
		res.warn("条目 %s 字节数与清单声明不符：实测 %d，声明 %d（按包内实际内容落位）",
			e.Entry, len(img), e.Size)
	}
	if e.SHA256 != "" && !strings.EqualFold(sha256Hex(img), e.SHA256) {
		res.warn("条目 %s 哈希与清单声明不符：实测 %s，声明 %s（按包内实际内容落位）",
			e.Entry, short(sha256Hex(img)), short(e.SHA256))
	}

	entry := snap.entry
	entry.Note = fmt.Sprintf("条目级覆盖 %s（原归档 %d 字节已整体备份；卸载=整文件还原）",
		e.Entry, snap.size)
	changed, err := replaceNPKEntry(full, e.Entry, img)
	if err != nil {
		return nil, err
	}
	if !changed {
		return nil, fmt.Errorf("NPK %s 里找不到条目 %s：条目级覆盖不做新建", e.Archive, e.Entry)
	}
	got, _, _ := FileSHA256(full)
	entry.InstalledSHA256 = got
	if err := upsertLayerEntry(client, m.ID, entry); err != nil {
		return nil, err
	}
	return &entry, nil
}

// runIndexRebuild 跑"重建 NPK 索引"脚本（原 resources mod 用的那支）。
// 索引文件先整文件备份；脚本产物按 produces/touches 之外的约定就是 op.Target。
func runIndexRebuild(client string, m *Manifest2, op ResOp, opts *LayerOptions, res *LayerResult) (*Entry, error) {
	pwsh, err := resolvePwsh(opts.PwshPath)
	if err != nil {
		return nil, err
	}
	full := filepath.Join(client, filepath.FromSlash(op.Target))
	orig, _, err := FileSHA256(full)
	if err != nil {
		return nil, err
	}
	entry := Entry{
		Kind:           ResKindIndexRebuild,
		Target:         op.Target,
		OriginalSHA256: orig,
		Note:           "重建 NPK 索引",
	}
	if orig != "" {
		backupRel := backupRel(m.ID, op.Target)
		backupAbs := filepath.Join(StateRoot(client), filepath.FromSlash(backupRel))
		if err := copyFileAtomic(full, backupAbs); err != nil {
			return nil, fmt.Errorf("备份原索引失败：%w", err)
		}
		entry.Backup = backupRel
	}
	if err := upsertLayerEntry(client, m.ID, entry); err != nil {
		return nil, err
	}
	work := defaultWorkName(op.Work, 1, "index")
	workDir := filepath.Join(workRoot(client, m.ID), work)
	if err := os.RemoveAll(workDir); err != nil {
		return nil, err
	}
	if err := os.MkdirAll(workDir, 0o755); err != nil {
		return nil, err
	}
	script := cleanLayerSource(LayerResource, op.Script)
	if err := runPackagedScript(m, pwsh, script, op.Args, client, workDir, opts.timeout()); err != nil {
		return nil, err
	}
	got, _, _ := FileSHA256(full)
	entry.InstalledSHA256 = got
	if err := upsertLayerEntry(client, m.ID, entry); err != nil {
		return nil, err
	}
	res.line("resource：%s 已重建（脚本 %s）", op.Target, script)
	return &entry, nil
}

// ---------------------------------------------------------------------------
// pvf 层
// ---------------------------------------------------------------------------

func applyPVFLayer(client string, m *Manifest2, reg *Registry, opts *LayerOptions, res *LayerResult) ([]Entry, error) {
	var entries []Entry
	for i := range m.Layers.PVF.Ops {
		op := &m.Layers.PVF.Ops[i]
		switch op.Kind {
		case PVFKindVerify:
			pwsh, err := resolvePwsh(opts.PwshPath)
			if err != nil {
				return entries, err
			}
			work := defaultWorkName(op.Work, i+1, "pvf")
			workDir := filepath.Join(workRoot(client, m.ID), work)
			if err := os.RemoveAll(workDir); err != nil {
				return entries, err
			}
			if err := os.MkdirAll(workDir, 0o755); err != nil {
				return entries, err
			}
			script := cleanLayerSource(LayerPVF, op.Script)
			if err := runPackagedScript(m, pwsh, script, op.Args, client, workDir, opts.timeout()); err != nil {
				return entries, fmt.Errorf("pvf 只读干跑校验失败：%w", err)
			}
			res.line("pvf：干跑校验通过（%s）", script)
		case PVFKindMerge:
			pwsh, err := resolvePwsh(opts.PwshPath)
			if err != nil {
				return entries, err
			}
			work := defaultWorkName(op.Work, i+1, "pvf")
			workDir := filepath.Join(workRoot(client, m.ID), work)
			if err := os.RemoveAll(workDir); err != nil {
				return entries, err
			}
			if err := os.MkdirAll(workDir, 0o755); err != nil {
				return entries, err
			}
			script := cleanLayerSource(LayerPVF, op.Script)
			if err := runPackagedScript(m, pwsh, script, op.Args, client, workDir, opts.timeout()); err != nil {
				return entries, fmt.Errorf("pvf 合并脚本失败：%w", err)
			}
			res.line("pvf：合并脚本完成（%s）", script)
			// 产物按 produces 声明成对替换（Script.pvf + sk.dat 必须成对）。
			for _, prod := range op.Produces {
				srcPath := filepath.Join(workDir, filepath.FromSlash(prod))
				if !fileExists(srcPath) {
					return entries, fmt.Errorf("pvf 合并脚本没有产出清单声明的 %s（工作目录 %s）", prod, workDir)
				}
				e, err := installFromDisk(client, m.ID, prod, srcPath)
				if err != nil {
					return entries, err
				}
				entries = append(entries, *e)
				res.line("pvf：替换 %s（脚本产物，装时实测哈希）", prod)
			}
		case PVFKindReplace:
			e, err := applyPackedFile(client, m, res, LayerPVF, op.Target, op.Source, op.SHA256, true)
			if err != nil {
				return entries, err
			}
			if e != nil {
				entries = append(entries, *e)
				res.line("pvf：替换 %s", op.Target)
			} else {
				res.line("pvf：%s 已是目标内容，跳过", op.Target)
			}
		case PVFKindTree:
			// 片段树：包内 `pvf/` 目录即清单（相对路径 = PVF 路径），逐片段判定覆盖/织入，
			// 一次性落进**客户端外层** Script.pvf，并留整档备份以便逐字节还原。
			//
			// 为什么装外层而不是内层：启动器的内层重生成门禁（键 = 三件套）会在任一变化时
			// 把内层重做 —— 只改内层的 mod 会被静默抹掉；改外层则内外同时生效。
			pkg, err := OpenPackage(m.PackagePath(), m.fromDir)
			if err != nil {
				return entries, fmt.Errorf("pvf 片段树：打不开 mod 包：%w", err)
			}
			// 片段**直接从包里读**（不落盘）：既省一趟 I/O，也避开
			// "暂存根 + PVF 深路径"顶到 MAX_PATH 的风险。
			// 覆盖/织入由 ApplyPVFEdits 自己判定（文件表里找得到=覆盖），
			// 所以这里**不**再解一次串池去预判。
			edits, err := ReadPVFEdits(pkg)
			pkg.Close()
			if err != nil {
				return entries, fmt.Errorf("pvf 片段树：读片段失败：%w", err)
			}
			if len(edits) == 0 {
				return entries, fmt.Errorf("pvf 片段树：包内没有 pvf/ 片段")
			}
			res.line("pvf：片段树 %d 条，开始落位（要剥壳并重写 726 MB 级的外层 Script.pvf，可能几十秒到几分钟）…",
				len(edits))
			out, err := InstallPVFTree(PVFInstallOptions{
				ClientDir: client,
				OuterPath: filepath.Join(client, "Script.pvf"),
				BackupDir: filepath.Join(StateRoot(client), "backups", m.ID),
				WorkDir:   filepath.Join(StateRoot(client), "work"),
				Progress:  func(s string) { res.line("%s", s) },
			}, edits)
			if err != nil {
				return entries, err
			}
			entries = append(entries, Entry{
				Kind:            "pvf." + PVFKindTree,
				Target:          "Script.pvf",
				Backup:          backupRel(m.ID, "Script.pvf"),
				OriginalSHA256:  out.OriginalSHA256,
				InstalledSHA256: out.InstalledSHA256,
				Note: fmt.Sprintf("片段树 %d 条（覆盖 %d / 织入 %d）；原外层 %d 字节已整档备份，卸载=逐字节还原",
					out.Fragments, out.Covered, out.Woven, out.OriginalSize),
			})
			res.line("pvf：片段树落位完成（覆盖 %d / 织入 %d，外层 %d → %d 字节）",
				out.Covered, out.Woven, out.OriginalSize, out.InstalledSize)
		default:
			return entries, fmt.Errorf("pvf 层未知 kind %q", op.Kind)
		}
	}
	// Script.pvf 与 sk.dat 必须成对：只登记了其中一个就拒绝（否则客户端与内层归档不匹配）。
	if err := assertPVFPairing(entries); err != nil {
		return entries, err
	}
	return entries, nil
}

// assertPVFPairing 校验本次 pvf 层的替换是否成对。
// 只在"替换了其中一个"时报错；两个都没替换（纯干跑）不报。
func assertPVFPairing(entries []Entry) error {
	var hasPVF, hasSK bool
	for _, e := range entries {
		// 片段树就地改**现役外层**，且用客户端当前那把 sk.dat 做剥壳/加壳 ——
		// sk.dat 依然配套，所以它不该被"成对替换"约束（那条规则的原意是整容器替换）。
		// 只豁免这一个 kind，不放宽成"任何 pvf 条目都不查配对"。
		if e.Kind == "pvf."+PVFKindTree {
			continue
		}
		switch strings.ToLower(filepath.Base(e.Target)) {
		case "script.pvf":
			hasPVF = true
		case "sk.dat":
			hasSK = true
		}
	}
	if hasPVF != hasSK {
		return fmt.Errorf("Script.pvf 与 sk.dat 必须成对替换（本次只处理了 %s）："+
			"只换一个会让客户端与内层归档不匹配", map[bool]string{true: "Script.pvf", false: "sk.dat"}[hasPVF])
	}
	return nil
}

// installFromDisk 把一个磁盘文件（脚本产物）装到客户端同名相对路径，并登记还原凭据。
func installFromDisk(client, modID, target, srcPath string) (*Entry, error) {
	full := filepath.Join(client, filepath.FromSlash(target))
	orig, _, err := FileSHA256(full)
	if err != nil {
		return nil, err
	}
	srcSHA, _, err := FileSHA256(srcPath)
	if err != nil {
		return nil, err
	}
	if strings.EqualFold(orig, srcSHA) {
		return &Entry{Kind: "pvf.produce", Target: target, OriginalSHA256: orig, InstalledSHA256: orig,
			Note: "已是脚本产物内容（幂等）"}, nil
	}
	e := Entry{Kind: "pvf.produce", Target: target, OriginalSHA256: orig,
		Note: "PVF 脚本产物（卸载=还原原文件）"}
	if orig != "" {
		backupRel := backupRel(modID, target)
		backupAbs := filepath.Join(StateRoot(client), filepath.FromSlash(backupRel))
		if err := copyFileAtomic(full, backupAbs); err != nil {
			return nil, err
		}
		e.Backup = backupRel
	}
	if err := upsertLayerEntry(client, modID, e); err != nil {
		return nil, err
	}
	if err := copyFileAtomic(srcPath, full); err != nil {
		return nil, err
	}
	got, _, _ := FileSHA256(full)
	e.InstalledSHA256 = got
	if err := upsertLayerEntry(client, modID, e); err != nil {
		return nil, err
	}
	return &e, nil
}

// ---------------------------------------------------------------------------
// 回滚一条条目（安装中途失败 / 卸载共用同一套还原语义）
// ---------------------------------------------------------------------------

// revertEntry 把一条已应用的条目还原到安装前状态。
//
//   - OriginalSHA256 == "" → 目标原本不存在 → 删除；
//   - 有备份 → 逐字节核对"现场是否还是我们装的状态"，是才还原；
//   - 现场已被第三方改动 → 保留现场并报错（绝不覆盖别人的改动）。
func revertEntry(client, modID string, e *Entry) error {
	full := filepath.Join(client, filepath.FromSlash(e.Target))
	cur, _, err := FileSHA256(full)
	if err != nil {
		return err
	}
	// 服务端层不是文件（它是模块里的目录），由调用方另行处理。
	if e.Kind == "server.package" || strings.HasPrefix(e.Kind, "server.") {
		return nil
	}
	if e.OriginalSHA256 == "" {
		if cur == "" {
			return nil // 已经不在
		}
		if e.InstalledSHA256 != "" && !strings.EqualFold(cur, e.InstalledSHA256) {
			return fmt.Errorf("现场已被改动（%s ≠ %s），拒绝删除：%s", short(cur), short(e.InstalledSHA256), e.Target)
		}
		return os.Remove(full)
	}
	if cur != "" && e.InstalledSHA256 != "" && strings.EqualFold(cur, e.InstalledSHA256) {
		// 现场正是我们装的状态 → 从备份还原。
	}
	if e.Backup == "" {
		return fmt.Errorf("缺少备份，无法还原：%s", e.Target)
	}
	backupAbs := filepath.Join(StateRoot(client), filepath.FromSlash(e.Backup))
	backupSHA, _, err := FileSHA256(backupAbs)
	if err != nil {
		return err
	}
	if backupSHA == "" {
		return fmt.Errorf("备份文件缺失：%s", e.Backup)
	}
	if !strings.EqualFold(backupSHA, e.OriginalSHA256) {
		return fmt.Errorf("备份内容与登记的原始哈希不符：%s", e.Backup)
	}
	if cur != "" && !strings.EqualFold(cur, e.InstalledSHA256) && !strings.EqualFold(cur, e.OriginalSHA256) {
		return fmt.Errorf("现场被第三方改动，拒绝还原：%s（现场 %s）", e.Target, short(cur))
	}
	return copyFileAtomic(backupAbs, full)
}

// ---------------------------------------------------------------------------
// 注册表（四层扩展读写）
// ---------------------------------------------------------------------------

// upsertEntry 把一条条目写进"该 mod 的记录"里（不存在则新建记录骨架）。
// 每次变更立即落盘：日志先于现场。
//
// 与 v1 的 upsertLayerEntry(reg, modID, e) 并存：v1 走"内存注册表 + 每步 saveRegistry"，
// 四层这条走"读改写 + 立即落盘"，两者的还原语义一致，只是调用形状不同。
func upsertLayerEntry(client, modID string, e Entry) error {
	reg, err := LoadRegistry(client)
	if err != nil {
		return err
	}
	rec := reg.find(modID)
	if rec == nil {
		reg.Mods = append(reg.Mods, ModRecord{ID: modID, Schema: Schema2})
		rec = reg.find(modID)
	}
	replaced := false
	for i := range rec.Entries {
		if rec.Entries[i].Target == e.Target {
			rec.Entries[i] = e
			replaced = true
			break
		}
	}
	if !replaced {
		rec.Entries = append(rec.Entries, e)
	}
	return saveRegistry(client, reg)
}

// upsertModRecord 覆盖写整条 mod 记录（安装收尾时用完整快照覆盖骨架）。
func upsertModRecord(client string, rec ModRecord) error {
	reg, err := LoadRegistry(client)
	if err != nil {
		return err
	}
	for i := range reg.Mods {
		if strings.EqualFold(reg.Mods[i].ID, rec.ID) {
			// 保留安装过程中即时写下的条目（它们带逐条还原凭据）。
			// 但**不能丢掉传入快照里的条目**：服务端层只在收尾快照里出现，
			// 它没有经过 upsertLayerEntry（没有文件级还原凭据），必须并进来。
			rec.Entries = mergeEntries(reg.Mods[i].Entries, rec.Entries)
			reg.Mods[i] = rec
			return saveRegistry(client, reg)
		}
	}
	reg.Mods = append(reg.Mods, rec)
	return saveRegistry(client, reg)
}

// RemoveModRecord 从注册表摘掉一条 mod 记录（卸载收尾）。
func RemoveModRecord(client, modID string) error {
	reg, err := LoadRegistry(client)
	if err != nil {
		return err
	}
	out := reg.Mods[:0]
	for _, m := range reg.Mods {
		if !strings.EqualFold(m.ID, modID) {
			out = append(out, m)
		}
	}
	reg.Mods = out
	return saveRegistry(client, reg)
}

// jsonMarshal 是测试与调试用的稳定 JSON 输出。
func jsonMarshal(v any) ([]byte, error) { return json.MarshalIndent(v, "", "  ") }

// withTimeout 给脚本步骤套一个带超时的 context。
func withTimeout(d time.Duration) (context.Context, context.CancelFunc) {
	if d <= 0 {
		d = 120 * time.Minute
	}
	return context.WithTimeout(context.Background(), d)
}

// mergeEntries 合并"即时写下的条目"与"收尾快照里的条目"。
//
// 为什么需要合并：文件级条目在应用时就已经 upsert 过（这样中断也能还原），
// 而服务端层条目**只在收尾快照里**出现（它没有文件级还原凭据，是一个目录级动作）。
// 只用其中一份都会丢东西：只留即时条目 → 服务端层消失；只留快照 → 文件级凭据消失。
//
// 合并规则：以 target 为键，快照（later）覆盖即时（earlier）；两边都保留顺序稳定。
func mergeEntries(earlier, later []Entry) []Entry {
	idx := map[string]int{}
	out := make([]Entry, 0, len(earlier)+len(later))
	for _, e := range earlier {
		idx[e.Target] = len(out)
		out = append(out, e)
	}
	for _, e := range later {
		if i, ok := idx[e.Target]; ok {
			out[i] = e
			continue
		}
		idx[e.Target] = len(out)
		out = append(out, e)
	}
	return out
}
