package modkit

import (
	"context"
	"crypto/sha256"
	"encoding/hex"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"strings"
	"time"
)

// Options 控制 Install/Uninstall 的行为；零值即最保守配置。
type Options struct {
	DryRun  bool
	Pwsh    string        // pwsh 可执行文件路径；空则自动探测
	Timeout time.Duration // 脚本步骤超时（默认 60 分钟）
	Emit    func(string)  // 进度输出；nil = 丢弃
}

func (o *Options) emit(msg string) {
	if o != nil && o.Emit != nil {
		o.Emit(msg)
	}
}

func (o *Options) timeout() time.Duration {
	if o == nil || o.Timeout <= 0 {
		return 60 * time.Minute
	}
	return o.Timeout
}

// Result 是一次安装/卸载的动作汇总。
type Result struct {
	ModID   string
	Applied int
	Already int
	Lines   []string
}

func (r *Result) line(format string, args ...any) {
	s := fmt.Sprintf(format, args...)
	r.Lines = append(r.Lines, s)
}

// Install 按清单把一个 mod 应用到客户端。全有或全无：任何冲突/阻塞都会
// 在动第一个字节之前被拒绝。重复安装是幂等的（已应用的步骤自动跳过）。
func Install(client string, m *Manifest, opts *Options) (*Result, error) {
	operation.Lock()
	defer operation.Unlock()
	res := &Result{ModID: m.ID}
	if opts == nil {
		opts = &Options{}
	}
	if !opts.DryRun && len(findClientProcesses()) > 0 {
		return res, fmt.Errorf("请先退出游戏，再安装/卸载 MOD")
	}
	reg, err := LoadRegistry(client)
	if err != nil {
		return res, err
	}
	pwsh := opts.Pwsh
	if pwsh == "" {
		pwsh = FindPwsh(client)
	}
	plan, err := BuildPlan(client, m, reg, pwsh)
	if err != nil {
		return res, err
	}
	for _, line := range plan.Format() {
		opts.emit(line)
	}
	if len(plan.Blocked) > 0 || plan.Conflicts > 0 {
		return res, fmt.Errorf("存在 %d 条冲突、%d 条阻塞，拒绝安装（详见上方报告）",
			plan.Conflicts, len(plan.Blocked))
	}
	if opts.DryRun {
		res.Already = plan.Already
		res.Applied = plan.Apply
		return res, nil
	}
	// 记录先建好：中途失败也留下可还原的凭据。
	rec := reg.find(m.ID)
	if rec == nil {
		reg.Mods = append(reg.Mods, ModRecord{ID: m.ID})
		rec = reg.find(m.ID)
	}
	rec.Name = m.Name
	rec.Version = m.Version
	rec.SourceRoot = m.Source.Root
	rec.ManifestSHA256 = m.ManifestSHA()
	rec.InstalledAt = time.Now().Format(time.RFC3339)
	rec.RequiresSnapshot = append([]string(nil), m.Requires...)
	if err := saveRegistry(client, reg); err != nil {
		return res, err
	}
	for _, step := range plan.Steps {
		if step.Status != StepApply {
			res.Already++
			continue
		}
		mt := step.Mount
		var err error
		switch mt.Kind {
		case KindFileAdd:
			err = applyFileAdd(client, m, reg, mt)
		case KindFileRepl:
			err = applyFileReplace(client, m, reg, mt)
		case KindExePatch:
			err = applyExePatch(client, m, reg, mt)
		case KindScriptRun:
			err = applyScript(client, m, reg, mt, opts, pwsh)
		}
		if err != nil {
			return res, fmt.Errorf("[%s] %s：%w", mt.Kind, mountLabel(mt), err)
		}
		res.Applied++
		res.line("已应用：%s %s", mt.Kind, mountLabel(mt))
		appendAudit(client, m.ID, "install."+mt.Kind, mt.Target, mt.Note)
	}
	if err := saveRegistry(client, reg); err != nil {
		return res, err
	}
	appendAudit(client, m.ID, "install.done", "", fmt.Sprintf("applied=%d already=%d", res.Applied, res.Already))
	return res, nil
}

func mountLabel(mt *Mount) string {
	if mt.Target != "" {
		return mt.Target
	}
	if mt.Script != "" {
		return mt.Script
	}
	return mt.Kind
}

func upsertEntry(reg *Registry, modID string, e Entry) {
	rec := reg.find(modID)
	key := normalizeKey(e.Target)
	for i := range rec.Entries {
		if normalizeKey(rec.Entries[i].Target) == key && key != "" {
			rec.Entries[i] = e
			return
		}
	}
	rec.Entries = append(rec.Entries, e)
}

func applyFileAdd(client string, m *Manifest, reg *Registry, mt *Mount) error {
	target := filepath.Join(client, filepath.FromSlash(mt.Target))
	live, _, err := FileSHA256(target)
	if err != nil {
		return err
	}
	src := m.ResolveSource(client, mt.Source)
	// 期望内容：清单声明优先；没声明（2026-10-06 起 size/sha256 可选）就用源文件实测哈希，
	// 口径与 classifyFileAdd 完全一致 —— 计划说"执行"、落位就不能反过来拒绝。
	want := mt.SHA256
	if want == "" && !strings.HasPrefix(mt.Source, "{work:") {
		if h, _, herr := FileSHA256(src); herr == nil {
			want = h
		}
	}
	if live != "" && want != "" && !strings.EqualFold(live, want) {
		return fmt.Errorf("目标已存在且内容不同：%s", mt.Target)
	}
	if live != "" && want == "" {
		return fmt.Errorf("目标已存在且清单未声明哈希，无法判定是否同一份内容：%s", mt.Target)
	}
	// 上次安装可能在中断后留下现场但没有日志：现场与清单一致时补记日志即可。
	if live == "" {
		if err := copyFileVerified(src, target, mt.Size, want); err != nil {
			return err
		}
		if want == "" {
			// {work} 产物：运行期实测哈希，作为卸载时的还原判据。
			if want, _, err = FileSHA256(target); err != nil {
				return err
			}
		}
	}
	upsertEntry(reg, m.ID, Entry{
		Kind: mt.Kind, Target: mt.Target,
		OriginalSHA256: "", InstalledSHA256: want, Note: mt.Note,
	})
	return saveRegistry(client, reg)
}

func applyFileReplace(client string, m *Manifest, reg *Registry, mt *Mount) error {
	target := filepath.Join(client, filepath.FromSlash(mt.Target))
	entry := findEntry(reg, m.ID, mt.Target)
	live, _, err := FileSHA256(target)
	if err != nil {
		return err
	}
	original := ""
	if live != "" {
		original = live
		if entry != nil && entry.OriginalSHA256 != "" {
			original = entry.OriginalSHA256 // 保留最初的原版凭据，重装不覆盖备份
		}
		if _, err = backupFile(client, m.ID, mt.Target, original); err != nil {
			return err
		}
	} else if entry == nil || entry.OriginalSHA256 != "" {
		// 现场缺失且没有"原版就不存在"的凭据：分类阶段本应报冲突，走到这里说明
		// 现场在计划之后被第三方删了，宁可拒绝也不静默当新增。
		return fmt.Errorf("替换目标不存在（新增文件应使用 file.add）：%s", mt.Target)
	}
	// 日志先落盘（Installed 已知：清单钉死的哈希或运行期实测），再动现场。
	installed := mt.SHA256
	upsertEntry(reg, m.ID, Entry{
		Kind: mt.Kind, Target: mt.Target, Backup: backupRel(m.ID, mt.Target),
		OriginalSHA256: original, InstalledSHA256: installed, Note: mt.Note,
	})
	if err := saveRegistry(client, reg); err != nil {
		return err
	}
	src := m.ResolveSource(client, mt.Source)
	if err := copyFileVerified(src, target, mt.Size, installed); err != nil {
		return err
	}
	if installed == "" {
		// {work} 脚本产物：运行期实测哈希并补进日志。
		h, _, err := FileSHA256(target)
		if err != nil {
			return err
		}
		upsertEntry(reg, m.ID, Entry{
			Kind: mt.Kind, Target: mt.Target, Backup: backupRel(m.ID, mt.Target),
			OriginalSHA256: original, InstalledSHA256: h, Note: mt.Note,
		})
		return saveRegistry(client, reg)
	}
	return nil
}

func applyExePatch(client string, m *Manifest, reg *Registry, mt *Mount) error {
	target := filepath.Join(client, filepath.FromSlash(mt.Target))
	live, _, err := FileSHA256(target)
	if err != nil {
		return err
	}
	if live == "" {
		return fmt.Errorf("目标不存在：%s", mt.Target)
	}
	// 业主 2026-10-06「去除 hash 校验」：整文件哈希门不再阻断，mt.SourceSHA256 退化成
	// **可选声明**（只用于如实报出"现场与声明不同"）。于是还原凭据只能以**现场**为准 ——
	// 登记一个不是现场的哈希，卸载时就会因为"备份与登记不符"而拒绝还原。
	// 补丁能不能打，由下面每一处 offset 的 before 字节比对逐条证明。
	original := live
	if !strings.EqualFold(live, mt.SourceSHA256) {
		// 声明与实际不同：不影响流程，但要在日志里留下"这次装的是哪一份 EXE"。
		appendAudit(client, m.ID, "exe.patch.source-mismatch", mt.Target,
			fmt.Sprintf("现场 %s ≠ 清单声明 %s（已按现场备份并施加补丁）", short(live), short(mt.SourceSHA256)))
	}
	if _, err = backupFileOpt(client, m.ID, mt.Target, original, true); err != nil {
		return err
	}
	// 日志先落盘，Installed 留空表示"补丁未完成"：此时卸载会按备份强制还原。
	upsertEntry(reg, m.ID, Entry{
		Kind: mt.Kind, Target: mt.Target, Backup: backupRel(m.ID, mt.Target),
		OriginalSHA256: original, InstalledSHA256: "", Note: mt.Note,
	})
	if err := saveRegistry(client, reg); err != nil {
		return err
	}
	f, err := os.OpenFile(target, os.O_RDWR, 0)
	if err != nil {
		return err
	}
	defer f.Close()
	for j, p := range mt.Patches {
		before, _ := hex.DecodeString(p.Before)
		after, _ := hex.DecodeString(p.After)
		buf := make([]byte, len(before))
		if _, err = f.ReadAt(buf, p.Offset); err != nil {
			return fmt.Errorf("补丁 #%d 读取失败：%w", j+1, err)
		}
		if !equalBytes(buf, before) {
			return fmt.Errorf("补丁 #%d 前置字节不符（偏移 %d）：现场 %x，期望 %x",
				j+1, p.Offset, buf, before)
		}
		if _, err = f.WriteAt(after, p.Offset); err != nil {
			return fmt.Errorf("补丁 #%d 写入失败：%w", j+1, err)
		}
	}
	if err = f.Sync(); err != nil {
		return err
	}
	// 复核：每一处都是 after，再算整文件哈希写进日志。
	for j, p := range mt.Patches {
		after, _ := hex.DecodeString(p.After)
		buf := make([]byte, len(after))
		if _, err = f.ReadAt(buf, p.Offset); err != nil || !equalBytes(buf, after) {
			return fmt.Errorf("补丁 #%d 复核失败", j+1)
		}
	}
	h := sha256.New()
	if _, err = f.Seek(0, io.SeekStart); err != nil {
		return err
	}
	if _, err = io.Copy(h, f); err != nil {
		return err
	}
	upsertEntry(reg, m.ID, Entry{
		Kind: mt.Kind, Target: mt.Target, Backup: backupRel(m.ID, mt.Target),
		OriginalSHA256: original, InstalledSHA256: hex.EncodeToString(h.Sum(nil)), Note: mt.Note,
	})
	return saveRegistry(client, reg)
}

func applyScript(client string, m *Manifest, reg *Registry, mt *Mount, opts *Options, pwsh string) error {
	workName := scriptWorkName(mt)
	workDir := filepath.Join(workRoot(client, m.ID), workName)
	// 包脚本要求输出目录是全新目录（拒绝覆盖产物），每次执行都重建。
	if err := os.RemoveAll(workDir); err != nil {
		return err
	}
	if err := os.MkdirAll(workDir, 0755); err != nil {
		return err
	}
	if mt.ReadOnly {
		// 只读脚本（如 PVF 干跑）：不快照、不还原，只要求退出码为 0。
		args := scriptArgs(client, m, mt, workDir)
		opts.emit(fmt.Sprintf("执行只读脚本：%s", mt.Script))
		out, err := runPwsh(context.Background(), pwsh, m.Source.Root, args, opts.emit, opts.timeout())
		if out != "" {
			opts.emit(out)
		}
		if err != nil {
			return fmt.Errorf("脚本执行失败：%w", err)
		}
		appendAudit(client, m.ID, "install.script.ro", mt.Script, mt.Note)
		return nil
	}
	// 快照 touches：先备份、先写日志（Installed 留空 = 脚本未完成态），
	// 再让脚本运行；脚本中途崩了也能从备份还原。
	for _, t := range mt.Touches {
		live, _, err := FileSHA256(filepath.Join(client, filepath.FromSlash(t)))
		if err != nil {
			return err
		}
		if live != "" {
			// 备份函数自带哈希复核；返回路径与 backupRel 规则一致，这里只借校验。
			if _, err = backupFile(client, m.ID, t, live); err != nil {
				return err
			}
		}
		upsertEntry(reg, m.ID, Entry{
			Kind: KindScriptRun, Target: t, Work: workName,
			Backup: backupRel(m.ID, t), OriginalSHA256: live, Note: mt.Note,
		})
	}
	if err := saveRegistry(client, reg); err != nil {
		return err
	}
	args := scriptArgs(client, m, mt, workDir)
	opts.emit(fmt.Sprintf("执行脚本：%s（工作目录 %s）", mt.Script, workDir))
	out, err := runPwsh(context.Background(), pwsh, m.Source.Root, args, opts.emit, opts.timeout())
	if out != "" {
		opts.emit(out)
	}
	if err != nil {
		return fmt.Errorf("脚本执行失败：%w", err)
	}
	for _, p := range mt.Produces {
		if _, _, err := FileSHA256(filepath.Join(client, filepath.FromSlash(p))); err != nil {
			return fmt.Errorf("产物缺失：%s（%w）", p, err)
		}
	}
	// touches 的新状态写进日志，脚本步骤从此可正常还原。
	for _, t := range mt.Touches {
		live, _, err := FileSHA256(filepath.Join(client, filepath.FromSlash(t)))
		if err != nil {
			return err
		}
		e := findEntry(reg, m.ID, t)
		if e == nil {
			return fmt.Errorf("内部错误：touch 日志丢失：%s", t)
		}
		e.InstalledSHA256 = live
	}
	return saveRegistry(client, reg)
}

func scriptWorkName(mt *Mount) string { return mt.defaultWorkName }

// scriptArgs 组装 pwsh 命令行：固定安全开关 + 包脚本路径 + 展开占位后的参数。
func scriptArgs(client string, m *Manifest, mt *Mount, workDir string) []string {
	args := make([]string, 0, len(mt.Args)+5)
	args = append(args, "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
		"-File", filepath.Join(m.Source.Root, filepath.FromSlash(mt.Script)))
	for _, a := range mt.Args {
		args = append(args, expandPlaceholders(a, client, m.Source.Root, workDir))
	}
	return args
}

func expandPlaceholders(s, client, pack, work string) string {
	r := strings.NewReplacer(
		"{client}", client,
		"{pack}", pack,
		"{work}", work,
	)
	return r.Replace(s)
}

func backupRel(modID, target string) string {
	return "backups/" + modID + "/" + target
}

func equalBytes(a, b []byte) bool {
	if len(a) != len(b) {
		return false
	}
	for i := range a {
		if a[i] != b[i] {
			return false
		}
	}
	return true
}
