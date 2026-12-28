// Package diag 把"故障现场"打包成一个诊断包：
// 启动器日志 + 日志面板快照 + 本次运行目录（服务端与客户端的启动记录）。
//
// 起因：玩家反馈"启动器说启动成功、游戏界面却没出来"时，需要的信息散落在
// %LOCALAPPDATA%\DFO115US\logs 与 server\work\dfo-lan\runtime\roles_* 两处，
// 让玩家自己找、自己挑文件很容易漏关键证据（例如只有 client.log 能证明客户端真被拉起）。
package diag

import (
	"archive/zip"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"sort"
	"strings"
	"time"

	"dfolauncher/internal/config"
	"dfolauncher/internal/logbus"
	"dfolauncher/internal/proc"
)

// Options 是导出诊断包的输入。
type Options struct {
	AppDir  string // 启动器数据目录（日志在其 logs 子目录）
	Root    string // 整合包根目录（可为空）
	RunDir  string // 本次运行目录（可为空：没启动过也能导出）
	Version string // 启动器版本
	Log     *logbus.Bus
}

// maxFileSize 是单个文件入包上限，超过则跳过并记入 skipped.txt。
const maxFileSize = 16 << 20

// panelLines 是写进诊断包的日志面板行数上限。
const panelLines = 400

// Export 生成诊断包，返回 zip 文件路径。
func Export(opt Options) (string, error) {
	if opt.AppDir == "" {
		return "", fmt.Errorf("未找到启动器数据目录")
	}
	dir := filepath.Join(opt.AppDir, "diagnostics")
	if err := os.MkdirAll(dir, 0o755); err != nil {
		return "", fmt.Errorf("创建诊断目录失败：%w", err)
	}
	dst := filepath.Join(dir, "diag-"+time.Now().Format("20060102-150405")+".zip")

	out, err := os.Create(dst)
	if err != nil {
		return "", fmt.Errorf("创建诊断包失败：%w", err)
	}
	zw := zip.NewWriter(out)
	var skipped []string

	writeText(zw, "README.txt", readme)
	writeText(zw, "summary.txt", summary(opt))

	// 启动器落盘日志（最近 3 个：跨天或崩溃时会分成多个文件）
	if logs, err := recentFiles(filepath.Join(opt.AppDir, "logs"), 3); err == nil {
		for _, p := range logs {
			addFile(zw, filepath.Join("launcher-logs", filepath.Base(p)), p, &skipped)
		}
	}

	// 日志面板的内存快照（玩家在界面上看到的那部分）
	writeText(zw, "launcher-panel.log", panelLog(opt.Log))

	// 本次运行目录：服务端 / probe / 客户端的启动记录都在这里
	if opt.RunDir != "" {
		if st, err := os.Stat(opt.RunDir); err == nil && st.IsDir() {
			_ = addTree(zw, "runtime-run", opt.RunDir, &skipped)
		}
	}

	if len(skipped) > 0 {
		writeText(zw, "skipped.txt", strings.Join(skipped, "\n")+"\n")
	}

	if err := zw.Close(); err != nil {
		_ = out.Close()
		return "", fmt.Errorf("写入诊断包失败：%w", err)
	}
	if err := out.Close(); err != nil {
		return "", err
	}
	return dst, nil
}

const readme = `诊断包内容

README.txt           本说明
summary.txt          环境摘要（版本、目录、客户端进程与 trace 状态、客户端目录可见性与卷类型、
                     probe.exe 指纹与自检结果、运行目录文件清单）
launcher-logs/       启动器自身日志（launcher-*.log；崩溃时另有 crash-*.log）
launcher-panel.log   界面右侧「运行日志」面板的内容
runtime-run/         本次（或最近一次）运行目录：
                       helper.err / helper.out    编排脚本的输出
                       gateway.err / gateway.out  服务端的输出
                       client.log                 客户端进程跟踪
                       client_trace.txt           客户端 trace 的解码副本

判读提示（重要）

  1. runtime-run\client.log 只有"客户端真的被拉起"时才会生成；
     如果它不存在，说明本次客户端根本没有启动起来。
  2. runtime-run\client_trace.txt 与 helper.out 是从客户端的 %USERPROFILE%\AppData\LocalLow\DNF\DFO.trc
     解码出来的，可能是客户端更早一次运行留下的旧内容 —— 不能单独当作"本次启动成功"的证据。
  3. summary.txt 里的"客户端 trace 最后更新时间"若停在很久以前，
     同样说明客户端此后没有启动过。
  4. summary.txt 里的「自检（probe.exe --net-check）：退出码 X」若 X 非 0，
     说明 probe.exe 的运行时环境异常（常见于安全软件拦截）。
     注意：probe.exe 在"看不到 <客户端目录>\DFO.exe"时会直接返回 3 且**不写任何日志**，
     这正是"秒退 + 零日志"现象的一种成因。
`

// summary 汇总一眼能看出问题的环境信息。
func summary(opt Options) string {
	var b strings.Builder
	fmt.Fprintf(&b, "DFO-115US 单机一键启动器 · 诊断包\n")
	fmt.Fprintf(&b, "生成时间：%s\n", time.Now().Format("2006-01-02 15:04:05"))
	fmt.Fprintf(&b, "启动器版本：%s\n", orNone(opt.Version))
	fmt.Fprintf(&b, "整合包目录：%s\n", orNone(opt.Root))
	fmt.Fprintf(&b, "客户端目录：%s\n", orNone(clientDir(opt.Root)))
	fmt.Fprintf(&b, "本次运行目录：%s\n", orNone(opt.RunDir))

	if pids := proc.FindByName("DFO.exe"); len(pids) == 0 {
		fmt.Fprintf(&b, "客户端进程：未运行\n")
	} else {
		fmt.Fprintf(&b, "客户端进程：DFO.exe 正在运行（PID %v）\n", pids)
	}

	if trace := tracePath(); trace != "" {
		if st, err := os.Stat(trace); err == nil {
			fmt.Fprintf(&b, "客户端 trace：%s（最后更新 %s）\n",
				trace, st.ModTime().Format("2006-01-02 15:04:05"))
		} else {
			fmt.Fprintf(&b, "客户端 trace：不存在（%s）\n", trace)
		}
	}

	fmt.Fprintf(&b, "\n")
	fmt.Fprint(&b, clientVisibility(clientDir(opt.Root)))
	fmt.Fprint(&b, probeReport(opt.Root))

	if opt.RunDir != "" {
		fmt.Fprintf(&b, "\n运行目录文件清单：\n")
		entries, err := os.ReadDir(opt.RunDir)
		if err != nil {
			fmt.Fprintf(&b, "  （读取失败：%v）\n", err)
		}
		for _, e := range entries {
			size := int64(0)
			if info, err := e.Info(); err == nil {
				size = info.Size()
			}
			fmt.Fprintf(&b, "  %-20s %9d 字节\n", e.Name(), size)
		}
	}
	return b.String()
}

// panelLog 把日志面板的内存内容导出为文本（只保留末尾若干行）。
func panelLog(bus *logbus.Bus) string {
	if bus == nil {
		return ""
	}
	lines := bus.Snapshot()
	if len(lines) > panelLines {
		lines = lines[len(lines)-panelLines:]
	}
	var b strings.Builder
	for _, l := range lines {
		fmt.Fprintf(&b, "[%s] %-5s %s\n", l.Time, l.Level, l.Text)
	}
	return b.String()
}

// ---------- 打包细节 ----------

func writeText(zw *zip.Writer, name, text string) {
	if text == "" {
		return
	}
	w, err := zw.Create(toSlash(name))
	if err != nil {
		return
	}
	_, _ = io.WriteString(w, text)
}

func addFile(zw *zip.Writer, name, src string, skipped *[]string) {
	st, err := os.Stat(src)
	if err != nil || !st.Mode().IsRegular() {
		return
	}
	if st.Size() > maxFileSize {
		*skipped = append(*skipped,
			fmt.Sprintf("%s（%.1f MB，超过单文件上限）", toSlash(name), float64(st.Size())/(1<<20)))
		return
	}
	f, err := os.Open(src)
	if err != nil {
		// 文件正被其它进程独占等情况：跳过即可，不影响其余内容
		return
	}
	defer f.Close()
	w, err := zw.Create(toSlash(name))
	if err != nil {
		return
	}
	_, _ = io.Copy(w, f)
}

func addTree(zw *zip.Writer, prefix, root string, skipped *[]string) error {
	return filepath.Walk(root, func(p string, info os.FileInfo, err error) error {
		if err != nil {
			return nil // 单个文件读不到不影响整体
		}
		if info.IsDir() {
			if p != root && skipDir(info.Name()) {
				return filepath.SkipDir
			}
			return nil
		}
		rel, rerr := filepath.Rel(root, p)
		if rerr != nil {
			return nil
		}
		addFile(zw, filepath.Join(prefix, rel), p, skipped)
		return nil
	})
}

// skipDir 报告该目录不入包：存档/数据库/缓存体积大且含隐私，与启动故障无关。
func skipDir(name string) bool {
	switch strings.ToLower(name) {
	case "pgdata", "storage", "update-cache", "update-backup":
		return true
	}
	return false
}

// recentFiles 返回 dir 下按修改时间从新到旧的 n 个普通文件。
func recentFiles(dir string, n int) ([]string, error) {
	entries, err := os.ReadDir(dir)
	if err != nil {
		return nil, err
	}
	type item struct {
		path string
		mod  time.Time
	}
	var items []item
	for _, e := range entries {
		if e.IsDir() {
			continue
		}
		info, err := e.Info()
		if err != nil {
			continue
		}
		items = append(items, item{filepath.Join(dir, e.Name()), info.ModTime()})
	}
	sort.Slice(items, func(i, j int) bool { return items[i].mod.After(items[j].mod) })
	if len(items) > n {
		items = items[:n]
	}
	out := make([]string, 0, len(items))
	for _, it := range items {
		out = append(out, it.path)
	}
	return out, nil
}

// ---------- 小工具 ----------

func clientDir(root string) string {
	if root == "" {
		return ""
	}
	return config.ClientDir(root)
}

// tracePath 返回 DFO 客户端自带 trace 文件的路径（客户端每次启动都会改写它）。
func tracePath() string {
	home, err := os.UserHomeDir()
	if err != nil || home == "" {
		return ""
	}
	return filepath.Join(home, "AppData", "LocalLow", "DNF", "DFO.trc")
}

func orNone(s string) string {
	if strings.TrimSpace(s) == "" {
		return "（未配置）"
	}
	return s
}

func toSlash(p string) string { return strings.ReplaceAll(p, "\\", "/") }
