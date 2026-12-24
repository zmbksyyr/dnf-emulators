package modkit

// pvfinstall.go —— pvf 片段树的**安装 / 卸载**引擎（业主 2026-10-07 口径的第一份可跑实现）。
//
// # 落位对象是外层，不是内层
//
// 服务端读内层，但启动器的**内层重生成门禁**（键 = DFO.exe + sk.dat + Script.pvf）会在
// 三件套任一变化时把内层整个重做 —— 只改内层的 mod 会被静默抹掉。所以装的是**外层**
// `Script.pvf`：外层一变，门禁下次自动从新外层重生成内层 ⇒ 客户端与服务端同时看到。
//
// # 为什么不复用存量内层
//
// 上一版设计想"编辑 <root>/server/work/client-build/Script.inner.pvf 再加壳"，
// 并加一条 `wrap(inner) == outer` 的安全闸。但那样仍然**依赖那份内层是新鲜的** ——
// 一旦过期，就会写出一份"带着旧内容的外层"，把玩家别处的改动**静默回退**掉。
// 现在改成**全程自洽**：
//
//	unwrap(现网外层) → 临时内层  →  ApplyPVFEdits →  编辑后内层  →  WrapClientPVF → 新外层
//
// 完全不读那份存量内层，从根上不存在"过期"这个失败模式。
//
// # 备份与还原
//
// 原外层整档备份（真档 726 MB），卸载时按登记的 sha 校验后逐字节还原。
// 快照成本与 NPK 侧同类（业主已明确不做该侧优化）。

import (
	"crypto/sha256"
	"encoding/hex"
	"fmt"
	"io"
	"os"
	"path/filepath"
)

// PVFInstallOptions 是一次 pvf 片段树装载的输入。
type PVFInstallOptions struct {
	// ClientDir 是客户端目录（里面要有 DFO.exe 与 sk.dat，用于解出段密钥）。
	ClientDir string
	// OuterPath 是客户端的 Script.pvf（被装载的那个）。
	OuterPath string
	// BackupDir 是原外层的备份落点（整档拷贝）。
	BackupDir string
	// WorkDir 是中间产物目录（临时内层）。**必填**（装载的暂存区是 726 MB 级的，
	// 不允许回落到 %TEMP% —— 玩家机上它可能在别的卷、可能被清理或很小）。
	WorkDir string
	// Progress 是逐阶段进度回调（可为 nil）。
	//
	// 装载要做四件几百 MB 级的事：剥壳现网外层 → 落位片段 → 加壳回外层 → 备份原外层，
	// 每件几十秒。不报进度的话界面在整段（几分钟）里一行不出，与真卡死无法区分。
	Progress func(string)
}

// progress 发一行阶段进度（Progress 为 nil 时丢弃）。
func (o PVFInstallOptions) progress(format string, args ...any) {
	if o.Progress != nil {
		o.Progress(fmt.Sprintf(format, args...))
	}
}

// PVFInstallResult 是一次装载的结果（登记到注册表要用的都在这里）。
type PVFInstallResult struct {
	Fragments       int
	Covered         int
	Woven           int
	OriginalSHA256  string
	InstalledSHA256 string
	BackupPath      string
	OriginalSize    int64
	InstalledSize   int64
}

func fileSHA256Of(path string) (string, int64, error) {
	f, err := os.Open(path)
	if err != nil {
		return "", 0, err
	}
	defer f.Close()
	h := sha256.New()
	n, err := io.Copy(h, f)
	if err != nil {
		return "", 0, err
	}
	return hex.EncodeToString(h.Sum(nil)), n, nil
}

// InstallPVFTree 把 edits 落进客户端外层 Script.pvf，并留一份原外层备份。
//
// 失败时保证**外层文件未被改动**：全过程只写中转文件，最后一步才原子替换。
// 中途失败会清掉本次的所有中转文件。
func InstallPVFTree(opts PVFInstallOptions, edits []PVFEdit) (res PVFInstallResult, retErr error) {
	if len(edits) == 0 {
		return res, fmt.Errorf("没有 pvf 片段可装载")
	}
	if opts.ClientDir == "" || opts.OuterPath == "" || opts.BackupDir == "" {
		return res, fmt.Errorf("ClientDir / OuterPath / BackupDir 都是必需的")
	}
	if _, err := os.Stat(opts.OuterPath); err != nil {
		return res, fmt.Errorf("客户端外层 Script.pvf 不可用：%w", err)
	}
	work := opts.WorkDir
	if work == "" {
		// **不**回落到 os.TempDir()：玩家机的 %TEMP% 可能在别的卷、可能被清理或很小，
		// 而装载的暂存区是 726 MB 级的（剥壳 + 编辑 + 加壳三份都在这里）。
		// 调用方必须显式给出落点（apply 侧给的是 StateRoot(client)/work）。
		return res, fmt.Errorf("必须显式给出 WorkDir（暂存区是 726 MB 级，不能落到 %%TEMP%%）")
	}
	if err := os.MkdirAll(work, 0o755); err != nil {
		return res, err
	}
	// 中转文件集中在同一个目录，便于一次性清理
	stage, err := os.MkdirTemp(work, "dfo-pvf-install-")
	if err != nil {
		return res, err
	}
	defer func() {
		if retErr != nil {
			os.RemoveAll(stage)
		}
	}()

	res.OriginalSHA256, res.OriginalSize, err = fileSHA256Of(opts.OuterPath)
	if err != nil {
		return res, fmt.Errorf("登记原外层指纹失败：%w", err)
	}

	// 1) 剥壳现网外层 → 临时内层（不读存量内层，避免"过期内层"那条静默回退路径）
	inner := filepath.Join(stage, "Script.inner.pvf")
	opts.progress("① 剥壳现网外层 Script.pvf（%d 字节）…", res.OriginalSize)
	if _, err := UnwrapClientPVF(opts.ClientDir, opts.OuterPath, inner); err != nil {
		return res, fmt.Errorf("剥壳现网外层失败：%w", err)
	}

	// 2) 单趟落位
	edited := filepath.Join(stage, "Script.inner.edited.pvf")
	opts.progress("② 落位 %d 条 pvf 片段…", len(edits))
	applyRes, err := ApplyPVFEdits(inner, edited, edits)
	if err != nil {
		return res, fmt.Errorf("落位 pvf 片段失败：%w", err)
	}
	res.Fragments = len(edits)
	res.Covered, res.Woven = applyRes.Covered, applyRes.Woven
	os.Remove(inner) // 726 MB，及时放掉

	// 3) 加壳回外层
	newOuter := filepath.Join(stage, "Script.pvf")
	opts.progress("③ 加壳回外层…")
	if _, err := WrapClientPVF(opts.ClientDir, edited, newOuter); err != nil {
		return res, fmt.Errorf("加壳回外层失败：%w", err)
	}
	os.Remove(edited)
	res.InstalledSHA256, res.InstalledSize, err = fileSHA256Of(newOuter)
	if err != nil {
		return res, err
	}

	// 4) 备份原外层（整档拷贝；同名已存在则报错，不覆盖别人的留档）
	opts.progress("④ 备份原外层（%d 字节）…", res.OriginalSize)
	if err := os.MkdirAll(opts.BackupDir, 0o755); err != nil {
		return res, err
	}
	res.BackupPath = filepath.Join(opts.BackupDir, "Script.pvf")
	// 已存在就**覆盖**（与 NPK 侧整档快照同口径）。
	//
	// 为什么不能"已存在就拒绝"：这个目录是**本 mod 自己的**（StateRoot/backups/<id>），
	// 而升级流程是"先按旧备份还原旧条目、再按新清单重放"——**还原并不会删掉备份文件**
	//（只有卸载才整目录删，见 uninstall*.go 的 RemoveAll(backupRoot)）。所以升级到 v2 时
	// 这里必然已存在一份 v1 留下的备份；"拒绝"的后果是**片段树 mod 根本没法升级**
	//（实测撞到：升级整次被拒）。
	if err := os.Remove(res.BackupPath); err != nil && !os.IsNotExist(err) {
		return res, fmt.Errorf("清理旧备份失败：%w", err)
	}
	if err := copyFile(opts.OuterPath, res.BackupPath); err != nil {
		return res, fmt.Errorf("备份原外层失败：%w", err)
	}
	// 备份必须与原档逐字节一致，否则宁可不装
	if sha, _, err := fileSHA256Of(res.BackupPath); err != nil || sha != res.OriginalSHA256 {
		os.Remove(res.BackupPath)
		return res, fmt.Errorf("备份校验失败（备份与原档不一致），已放弃装载")
	}

	// 5) 原子替换：先落到同目录的新名字再 rename（同卷 rename 是原子的）
	//    这样"外层被写了一半"这种状态不会出现。
	tmpNext := opts.OuterPath + ".115us-mod-new"
	if err := copyFile(newOuter, tmpNext); err != nil {
		return res, fmt.Errorf("写出外层失败：%w", err)
	}
	if sha, _, err := fileSHA256Of(tmpNext); err != nil || sha != res.InstalledSHA256 {
		os.Remove(tmpNext)
		return res, fmt.Errorf("新外层校验失败，已放弃装载（原档未动）")
	}
	if err := os.Rename(tmpNext, opts.OuterPath); err != nil {
		os.Remove(tmpNext)
		return res, fmt.Errorf("替换外层失败（原档未动）：%w", err)
	}
	return res, nil
}

// RestoreClientPVF 卸载：把外层还原成备份的那一份。
//
// 还原前按登记值校验**当前**外层 —— 若外面已经被别人改过（sha 不是我们装进去的那个），
// 拒绝还原并让人来核，绝不覆盖第三方改动。这与 NPK 侧 revertEntry 的口径一致。
func RestoreClientPVF(outerPath, backupPath, installedSHA256 string) error {
	cur, _, err := fileSHA256Of(outerPath)
	if err != nil {
		return fmt.Errorf("读当前外层失败：%w", err)
	}
	if installedSHA256 != "" && cur != installedSHA256 {
		return fmt.Errorf("当前外层已被改动（%s ≠ 登记的 %s），拒绝还原：%s",
			shortSHA(cur), shortSHA(installedSHA256), outerPath)
	}
	bsha, _, err := fileSHA256Of(backupPath)
	if err != nil {
		return fmt.Errorf("读备份失败：%w", err)
	}
	tmp := outerPath + ".115us-mod-restore"
	if err := copyFile(backupPath, tmp); err != nil {
		return fmt.Errorf("写出还原件失败：%w", err)
	}
	if sha, _, err := fileSHA256Of(tmp); err != nil || sha != bsha {
		os.Remove(tmp)
		return fmt.Errorf("还原件校验失败，已放弃（原档未动）")
	}
	if err := os.Rename(tmp, outerPath); err != nil {
		os.Remove(tmp)
		return fmt.Errorf("替换外层失败（原档未动）：%w", err)
	}
	return nil
}

func shortSHA(s string) string {
	if len(s) > 12 {
		return s[:12]
	}
	return s
}

func copyFile(src, dst string) error {
	in, err := os.Open(src)
	if err != nil {
		return err
	}
	defer in.Close()
	out, err := os.OpenFile(dst, os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0o600)
	if err != nil {
		return err
	}
	defer out.Close()
	if _, err := io.Copy(out, in); err != nil {
		return err
	}
	if err := out.Sync(); err != nil {
		return err
	}
	return out.Close()
}
