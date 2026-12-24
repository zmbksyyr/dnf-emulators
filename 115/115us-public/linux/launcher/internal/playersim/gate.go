package playersim

// Gate 是"发版前门禁"的完整动作：造干净环境 → 跑用例 → 清理 → 给退出码。
//
// 与 RunScenario 的分工：RunScenario 是**被测动作**（在给定的根目录上跑启动器那条补齐链路），
// Gate 负责把"玩家现场"摆出来 —— %TEMP% 下开一个全新目录，里面只放一个启动器 exe，
// 然后按 Options.Runner 决定谁来跑：
//
//	inproc：本进程跑（缺省；不需要任何权限）
//	exe   ：让干净目录里那个 exe 自己跑（--playersim=<用例>，最接近玩家现场）
//	auto  ：先试 exe，起不来就退回本进程并写明原因
//
// 跑完一律清理临时目录（--keep 可保留），并顺手清掉目录里可能出现的 *.admin-guard。

import (
	"archive/zip"
	"context"
	"encoding/json"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"sort"
	"strings"
	"time"

	"dfolauncher/internal/config"
	"dfolauncher/internal/proc"
	"dfolauncher/internal/update"
)

// Gate 造干净环境、跑用例、清理，并返回可直接打印的报告。
func Gate(o Options) (Result, error) {
	o = o.withDefaults()
	start := time.Now()

	base := strings.TrimSpace(o.TempBase)
	if base == "" {
		base = os.TempDir()
	}
	if err := os.MkdirAll(base, 0o755); err != nil {
		return Result{}, fmt.Errorf("临时目录的父目录建不出来：%w", err)
	}
	dir, err := os.MkdirTemp(base, "df-playersim-")
	if err != nil {
		return Result{}, fmt.Errorf("造临时目录失败：%w", err)
	}
	keepDir := o.Keep

	var sb strings.Builder
	sb.WriteString("════════════════════════════════════════════════════════════════\n")
	sb.WriteString("DFO-115US「从零拉取」自检 · 干净环境（Gate）\n")
	sb.WriteString(fmt.Sprintf("时间：%s\n", start.Format("2006-01-02 15:04:05")))
	sb.WriteString(fmt.Sprintf("用例：%s —— %s\n", o.Case, CaseLabel(o.Case)))
	sb.WriteString(fmt.Sprintf("临时目录：%s\n", dir))

	// seal 收尾：写汇总、清理临时目录、把报告装进 Result。
	// reason 非空即 FAIL（环境没摆成，或 exe 自己跑的退出码不为 0）。
	seal := func(pass bool, checks []Check, reason string) Result {
		if !pass {
			sb.WriteString("\n────────────────────────────────────────────────────────────────\n")
			if reason != "" {
				sb.WriteString("汇总：FAIL —— " + reason + "\n")
			} else {
				sb.WriteString("汇总：FAIL\n")
			}
			sb.WriteString("退出码：1\n")
		}
		res := Result{
			Case:    o.Case,
			Root:    dir,
			Pass:    pass,
			Checks:  checks,
			Elapsed: time.Since(start),
		}
		res.Text = sb.String()
		if o.ReportPath != "" {
			_ = os.WriteFile(o.ReportPath, []byte(res.Text), 0o644)
		}
		cleanup(dir, keepDir)
		if !keepDir {
			res.Text = strings.Replace(res.Text, "临时目录："+dir+"\n", "临时目录："+dir+"（已删除）\n", 1)
		}
		return res
	}

	// 环境搭建：offline 用例的被测对象是离线包本身（它自带启动器 exe）；
	// 其余用例的前提是"干净目录里只有启动器 exe"。
	if o.Case != CaseOffline {
		exe := strings.TrimSpace(o.ExePath)
		if exe == "" {
			exe = DefaultExePath()
		}
		if exe == "" || !isFile(exe) {
			sb.WriteString(fmt.Sprintf("启动器 exe：没找到（%s）\n", dashIfEmpty(exe)))
			sb.WriteString("  说明：empty / no-network / bad-primary 需要一个启动器 exe 作为被测对象；\n")
			sb.WriteString("        用 --exe <路径> 指定（缺省取仓库根的 DFO-115US单机一键启动器.exe）\n")
			return seal(false, []Check{{Name: "环境准备", OK: false, Detail: "找不到启动器 exe"}},
				"找不到启动器 exe（"+dashIfEmpty(exe)+"）"), nil
		}
		sha, _ := update.FileSHA256(exe)
		size := int64(-1)
		if info, statErr := os.Stat(exe); statErr == nil {
			size = info.Size()
		}
		dst := filepath.Join(dir, filepath.Base(exe))
		if err := copyFile(exe, dst); err != nil {
			sb.WriteString(fmt.Sprintf("复制启动器 exe 失败：%v\n", err))
			return seal(false, []Check{{Name: "环境准备", OK: false, Detail: err.Error()}},
				"复制启动器 exe 失败："+err.Error()), nil
		}
		sb.WriteString(fmt.Sprintf("启动器 exe：%s（%s，sha256 %s）\n", filepath.Base(exe), fmtBytes(size), shortHash(sha)))
		if v := launcherVersion(exe); v != "" {
			sb.WriteString(fmt.Sprintf("  启动器版本：%s（来自同目录 version.json）\n", v))
		}
		sb.WriteString(fmt.Sprintf("  来源：%s\n", exe))
		sb.WriteString("  目录里只有这一个文件 —— 这就是玩家拿到手的现场\n")
	} else {
		if o.OfflinePack == "" {
			o.OfflinePack = FindOfflinePack(DefaultRepoRoot())
		}
		sb.WriteString(fmt.Sprintf("离线自用包：%s\n", dashIfEmpty(o.OfflinePack)))
		sb.WriteString("  被测对象是这份离线包本身（它自带启动器 exe、服务端程序与配置）\n")
		// 让 exe 自己跑时，包必须**先**解开：那份 exe 就在包里，不解开就没有可探的对象。
		// （inproc 时由 prepareOffline 解，报告里能看到"已解压 N 个文件"。）
		if (o.Runner == RunnerExe || o.Runner == RunnerAuto) && o.OfflinePack != "" && isFile(o.OfflinePack) {
			if n, err := unzipInto(o.OfflinePack, dir); err != nil {
				sb.WriteString(fmt.Sprintf("  解压失败：%v\n", err))
				return seal(false, []Check{{Name: "环境准备", OK: false, Detail: err.Error()}},
					"离线包解压失败："+err.Error()), nil
			} else {
				sb.WriteString(fmt.Sprintf("  已先解开 %d 个文件（exe 运行者需要包里那份启动器）\n", n))
			}
		}
	}

	// 谁来跑。
	runner := o.Runner
	viaExe := false
	if runner == RunnerExe || runner == RunnerAuto {
		probeExe := filepath.Join(dir, filepath.Base(firstNonEmpty(o.ExePath, DefaultExePath())))
		if o.Case == CaseOffline {
			probeExe = filepath.Join(dir, "DFO-115US单机一键启动器.exe")
		}
		ok, why := exeSupportsSelfCheck(probeExe)
		switch {
		case ok:
			viaExe = true
		case runner == RunnerExe:
			sb.WriteString(fmt.Sprintf("运行者：exe（失败：%s）\n", why))
			return seal(false, []Check{{Name: "让 exe 自己跑", OK: false, Detail: why}},
				"启动器 exe 跑不了自检："+why), nil
		default:
			sb.WriteString(fmt.Sprintf("运行者：auto → 退回本进程（%s）\n", why))
		}
	}
	switch {
	case viaExe:
		sb.WriteString("运行者：exe —— 干净目录里那份启动器自己跑补齐链路（--playersim=" + o.Case + "）\n")
	case runner == RunnerAuto:
		sb.WriteString("运行者：inproc —— 本进程跑启动器那条补齐链路（prebuilt.Ensure）\n")
	default:
		sb.WriteString("运行者：inproc —— 本进程跑启动器那条补齐链路（prebuilt.Ensure）\n")
	}
	sb.WriteString("════════════════════════════════════════════════════════════════\n")

	var scenario Result
	if viaExe {
		out, code, runErr := runViaExe(dir, o)
		sb.WriteString(out)
		switch {
		case runErr != nil:
			sb.WriteString(fmt.Sprintf("\n（运行启动器 exe 失败：%v）\n", runErr))
		default:
			sb.WriteString(fmt.Sprintf("\n（启动器 exe 退出码：%d）\n", code))
		}
		scenario = Result{Case: o.Case, Root: dir, Pass: runErr == nil && code == 0}
		if runErr != nil {
			return seal(false, []Check{{Name: "让 exe 自己跑", OK: false, Detail: runErr.Error()}},
				"运行启动器 exe 失败："+runErr.Error()), nil
		}
		if code != 0 {
			return seal(false, []Check{{Name: "让 exe 自己跑", OK: false, Detail: fmt.Sprintf("退出码 %d", code)}},
				fmt.Sprintf("启动器 exe 自己跑出来的结论是 FAIL（退出码 %d），明细见上面它的报告", code)), nil
		}
	} else {
		scenario = RunScenario(dir, o)
		sb.WriteString(scenario.Text)
	}

	sb.WriteString("\n────────────────────────────────────────────────────────────────\n")
	sb.WriteString(fmt.Sprintf("半成品残留：%s\n", residueText(dir)))
	if keepDir {
		sb.WriteString("保留临时目录（--keep）：跑完不删\n")
	} else {
		sb.WriteString("清理：跑完自动删除临时目录（--keep 可保留）\n")
	}
	return seal(scenario.Pass, scenario.Checks, ""), nil
}

// cleanup 清掉自检自己造的临时目录，并顺手清掉目录里可能出现的 *.admin-guard。
//
// 只动 dir 之内：业主的整合包与 tools/ 全程只读。
func cleanup(dir string, keep bool) {
	if dir == "" {
		return
	}
	sweepAdminGuards(dir)
	if keep {
		return
	}
	_ = os.RemoveAll(dir)
}

// sweepAdminGuards 删掉目录里的 *.admin-guard（存储租约文件）。
//
// 为什么在自检里也要清：服务端的 SQLite 档会在库文件旁留 <库>.admin-guard，一次异常退出的
// 验证跑可能把它留在临时目录里；--keep 时它会被一起留下，下次看到容易误判成"残留"。
func sweepAdminGuards(dir string) int {
	n := 0
	_ = filepath.WalkDir(dir, func(path string, d os.DirEntry, err error) error {
		if err != nil || d.IsDir() {
			return nil
		}
		if !strings.HasSuffix(strings.ToLower(d.Name()), ".admin-guard") {
			return nil
		}
		if os.Remove(path) == nil {
			n++
		}
		return nil
	})
	return n
}

// runViaExe 让干净目录里那个启动器 exe 自己跑一个用例，并把它的输出原样接回来。
//
// 环境变量是与 exe 的契约（见 cmd/launcher/cli.go 的 --playersim 接线）：
//
//	DFO_ROOT                   被测根目录（必须钉死，否则 exe 会照它自己的规则找到别的包）
//	DFO_PLAYERSIM_ALLOW_SETUP  允许改动被测目录里的设置（no-network / bad-primary 要用）
//	DFO_PLAYERSIM_OFFLINE_PACK 离线包路径（offline 用例）
//	DFO_PLAYERSIM_REPORT       让 exe 额外把报告写一份到文件（GUI 子系统下 stdout 可能没人接）
func runViaExe(dir string, o Options) (string, int, error) {
	exe := ""
	for _, name := range []string{
		filepath.Base(firstNonEmpty(o.ExePath, DefaultExePath())),
		"DFO-115US单机一键启动器.exe",
	} {
		p := filepath.Join(dir, name)
		if isFile(p) {
			exe = p
			break
		}
	}
	if exe == "" {
		return "", -1, fmt.Errorf("干净目录里没有启动器 exe")
	}
	ctx, cancel := context.WithTimeout(context.Background(), o.ExeTimeout)
	defer cancel()
	cmd := proc.CommandContext(ctx, exe, "--playersim="+o.Case)
	cmd.Dir = dir
	env := append(os.Environ(),
		"DFO_ROOT="+dir,
		"DFO_PLAYERSIM_ALLOW_SETUP=1",
		"DFO_PLAYERSIM_REPORT="+filepath.Join(dir, "playersim-report.txt"),
	)
	if o.OfflinePack != "" {
		env = append(env, "DFO_PLAYERSIM_OFFLINE_PACK="+o.OfflinePack)
	}
	cmd.Env = env
	out, runErr := cmd.CombinedOutput()
	code := 0
	if cmd.ProcessState != nil {
		code = cmd.ProcessState.ExitCode()
	}
	if ctx.Err() != nil {
		return string(out), code, fmt.Errorf("超过墙钟上限 %s，已中止", fmtDur(o.ExeTimeout))
	}
	return string(out), code, runErr
}

// exeSupportsSelfCheck 报告"干净目录里那份 exe 能不能跑自检"。
//
// 判据与启动器自己的子命令能力探测同法（跑 `<exe> --help` 看输出里有没有 --playersim）：
// 老构建不认识这个开关，会**直接拉起图形界面**（tryCLI 对不认识的开关一律交回界面）——
// 自动化门禁里绝不能出现一个再也不退出的窗口，所以必须先探能力再决定跑不跑。
func exeSupportsSelfCheck(exe string) (bool, string) {
	if !isFile(exe) {
		return false, "目录里没有 " + filepath.Base(exe)
	}
	help, ok := proc.HelpOutput(exe)
	if !ok {
		return false, "跑 `<exe> --help` 起不来（多半是未提权：这份 exe 带 requireAdministrator 清单；" +
			"也可能被安全软件拦下）→ 请用管理员 PowerShell，或改用 --runner=inproc"
	}
	if !strings.Contains(help, "--playersim") {
		return false, "这份 exe 不认识 --playersim（是改动之前的旧构建）→ 先重新构建启动器，或改用 --runner=inproc"
	}
	return true, ""
}

// DefaultExePath 返回"该被放进干净目录的启动器 exe"：仓库根的 DFO-115US单机一键启动器.exe。
//
// 顺序：环境变量 DFO_PLAYERSIM_EXE → 仓库根的 exe → 可执行文件所在目录及其父目录的 exe。
func DefaultExePath() string {
	if v := strings.TrimSpace(os.Getenv("DFO_PLAYERSIM_EXE")); v != "" {
		return v
	}
	const name = "DFO-115US单机一键启动器.exe"
	var dirs []string
	if root := DefaultRepoRoot(); root != "" {
		dirs = append(dirs, root)
	}
	if d := exeDir(); d != "" {
		dirs = append(dirs, d, filepath.Dir(d))
	}
	if cwd, err := os.Getwd(); err == nil {
		dirs = append(dirs, cwd, filepath.Dir(cwd))
	}
	for _, d := range dirs {
		p := filepath.Join(d, name)
		if isFile(p) {
			return p
		}
	}
	return ""
}

// DefaultRepoRoot 找本仓库根目录（含 go.mod 且它写着 module dfolauncher）。
//
// 从可执行文件所在目录与当前目录各自向上找 4 层；找不到返回空串。只用来定位"该复制哪个 exe"
// 与"离线包可能在哪"，找不到也只是少一条便利路径（可用 --exe / --offline-pack 指定）。
func DefaultRepoRoot() string {
	var starts []string
	if d := exeDir(); d != "" {
		starts = append(starts, d)
	}
	if cwd, err := os.Getwd(); err == nil {
		starts = append(starts, cwd)
	}
	for _, start := range starts {
		if root := findRepoRootUpward(start, 4); root != "" {
			return root
		}
	}
	return ""
}

// findRepoRootUpward 从 dir 起向上找含 go.mod（且写着 module dfolauncher）的目录。
func findRepoRootUpward(dir string, maxUp int) string {
	for i := 0; i <= maxUp; i++ {
		mod := filepath.Join(dir, "go.mod")
		if data, err := os.ReadFile(mod); err == nil {
			if strings.Contains(string(data), "module dfolauncher") {
				return dir
			}
		}
		parent := filepath.Dir(dir)
		if parent == dir || parent == "" {
			break
		}
		dir = parent
	}
	return ""
}

func exeDir() string {
	exe, err := os.Executable()
	if err != nil {
		return ""
	}
	return filepath.Dir(exe)
}

// FindOfflinePack 找离线自用包（DFO-115US-离线自用包-*.zip），返回最新的那一份（没有则空串）。
//
// 搜索范围：调用方给的 hints 与它们各自的上两级、可执行文件所在目录、当前目录与它们各自的上两级
// —— 离线包通常躺在整合包同级（例如 C:\Game\dof\115us\）或仓库根。可用 --offline-pack 显式指定。
func FindOfflinePack(hints ...string) string {
	seen := map[string]bool{}
	var dirs []string
	add := func(d string) {
		d = strings.TrimSpace(d)
		if d == "" {
			return
		}
		key := strings.ToLower(filepath.Clean(d))
		if seen[key] || !isDir(d) {
			return
		}
		seen[key] = true
		dirs = append(dirs, d)
	}
	walks := append([]string{}, hints...)
	walks = append(walks, exeDir(), cwdOrEmpty())
	for _, start := range walks {
		d := start
		for i := 0; i < 3 && d != ""; i++ {
			add(d)
			parent := filepath.Dir(d)
			if parent == d {
				break
			}
			d = parent
		}
	}
	var found []string
	for _, d := range dirs {
		entries, err := os.ReadDir(d)
		if err != nil {
			continue
		}
		for _, e := range entries {
			if e.IsDir() {
				continue
			}
			name := e.Name()
			if strings.HasPrefix(name, "DFO-115US-离线自用包") && strings.HasSuffix(strings.ToLower(name), ".zip") {
				found = append(found, filepath.Join(d, name))
			}
		}
	}
	if len(found) == 0 {
		return ""
	}
	sort.Slice(found, func(i, j int) bool {
		si, ei := os.Stat(found[i])
		sj, ej := os.Stat(found[j])
		if ei == nil && ej == nil {
			return si.ModTime().After(sj.ModTime())
		}
		return found[i] > found[j]
	})
	return found[0]
}

func cwdOrEmpty() string {
	cwd, err := os.Getwd()
	if err != nil {
		return ""
	}
	return cwd
}

// copyFile 复制文件（启动器 exe 进干净目录）。
func copyFile(src, dst string) error {
	in, err := os.Open(src)
	if err != nil {
		return err
	}
	defer in.Close()
	out, err := os.OpenFile(dst, os.O_CREATE|os.O_WRONLY|os.O_TRUNC, 0o644)
	if err != nil {
		return err
	}
	if _, err := io.Copy(out, in); err != nil {
		_ = out.Close()
		return err
	}
	return out.Close()
}

// unzipInto 把 zip 解到 dest（离线自用包用），返回写出的文件数。
//
// 与启动器那条取包链路里的解压是两件事：这里是**测试环境搭建**（把离线包摆成玩家现场），
// 不是"补齐"本身。路径逐项校验必须落在 dest 之内，压缩包里的绝对路径或 .. 一律拒绝。
func unzipInto(zipPath, dest string) (int, error) {
	r, err := zip.OpenReader(zipPath)
	if err != nil {
		return 0, err
	}
	defer r.Close()
	base, err := filepath.Abs(dest)
	if err != nil {
		return 0, err
	}
	n := 0
	for _, f := range r.File {
		rel := filepath.FromSlash(strings.TrimLeft(f.Name, "/"))
		target := filepath.Join(base, rel)
		clean := filepath.Clean(target)
		if clean != base && !strings.HasPrefix(clean, base+string(os.PathSeparator)) {
			return n, fmt.Errorf("压缩包内路径越界：%s", f.Name)
		}
		if f.FileInfo().IsDir() {
			if err := os.MkdirAll(clean, 0o755); err != nil {
				return n, err
			}
			continue
		}
		if err := os.MkdirAll(filepath.Dir(clean), 0o755); err != nil {
			return n, err
		}
		rc, err := f.Open()
		if err != nil {
			return n, err
		}
		out, err := os.OpenFile(clean, os.O_CREATE|os.O_WRONLY|os.O_TRUNC, 0o644)
		if err != nil {
			_ = rc.Close()
			return n, err
		}
		_, copyErr := io.Copy(out, rc)
		_ = rc.Close()
		if copyErr != nil {
			_ = out.Close()
			return n, copyErr
		}
		if err := out.Close(); err != nil {
			return n, err
		}
		n++
	}
	return n, nil
}

// firstNonEmpty 返回第一个非空串（缺省值链用）。
func firstNonEmpty(values ...string) string {
	for _, v := range values {
		if strings.TrimSpace(v) != "" {
			return v
		}
	}
	return ""
}

// launcherVersion 读 exe 旁边的 version.json 里的版本号（读不到就返回空串）。
//
// 门禁报告里要能一眼看出"这一次测的是哪一版启动器"：exe 的 sha256 已经钉死了字节，
// 版本号只是给人看的（version.json 与 exe 同目录发布，见仓库根）。
func launcherVersion(exePath string) string {
	data, err := os.ReadFile(filepath.Join(filepath.Dir(exePath), "version.json"))
	if err != nil {
		return ""
	}
	var doc struct {
		Version string `json:"version"`
	}
	if json.Unmarshal(config.TrimBOM(data), &doc) != nil {
		return ""
	}
	return strings.TrimSpace(doc.Version)
}
