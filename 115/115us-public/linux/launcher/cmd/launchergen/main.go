// [115US-NEW:launchergen] 二开新增（上游基线无此文件）
// Command launchergen 是 DFOplayer 登录器的服主后台工具：
// 输入外网服务器地址 → 加密生成 dfoconfig.dll。
//
// 使用流程：
//  1. 服主在本工具里填服务器 IP/域名与 gmtool 端口，点生成；
//  2. 把生成的 dfoconfig.dll 与 clientlogin.exe 放同一目录打包分发给玩家；
//  3. 玩家的 clientlogin.exe 启动时自动解密读取该文件，无需手动填地址即可外网访问；
//  4. 换地址时重新生成 DLL 并重新分发即可。
//
// 诊断：每次运行把启动里程碑与界面意图写进 <exe目录>\launchergen.log
// （2026-10-18 排障引入，界面通道稳定后可移除）。
// 界面状态（上次填写的 host/port/name）落在 <exe目录>\launchergen.json。
package main

import (
	"encoding/json"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"strconv"
	"strings"
	"sync"
	"time"

	"dfolauncher/internal/appui"
	"dfolauncher/internal/clientlogin"
)

const version = "0.1.0"

// ---------- 诊断日志 ----------
var (
	diagMu sync.Mutex
	diagF  *os.File
)

func diagOpen(exeDir string) {
	f, err := os.OpenFile(filepath.Join(exeDir, "launchergen.log"), os.O_CREATE|os.O_APPEND|os.O_WRONLY, 0o644)
	if err == nil {
		diagF = f
	}
}

func diag(format string, args ...any) {
	line := time.Now().Format("2006-01-02 15:04:05.000") + " " + fmt.Sprintf(format, args...)
	diagMu.Lock()
	defer diagMu.Unlock()
	if diagF != nil {
		_, _ = diagF.WriteString(line + "\r\n")
		_ = diagF.Sync()
	}
	fmt.Fprintln(os.Stderr, line)
}

// ---------- 界面状态持久化（记住上次填写的内容） ----------

// genState 是界面表单的上次填写值，落在 <exe目录>\launchergen.json，
// 供下次打开时回填。
type genState struct {
	Host string `json:"host"`
	Port string `json:"port"`
	Name string `json:"name"`
}

func statePath(exeDir string) string { return filepath.Join(exeDir, "launchergen.json") }

// loadState 读回上次填写值；没有或损坏时返回只有默认端口的空状态。
func loadState(exeDir string) genState {
	st := genState{Port: "8090"}
	data, err := os.ReadFile(statePath(exeDir))
	if err != nil {
		return st
	}
	var raw genState
	if err := json.Unmarshal(data, &raw); err != nil {
		return st
	}
	raw.Port = strings.TrimSpace(raw.Port)
	if raw.Port == "" {
		raw.Port = "8090"
	}
	return raw
}

func saveState(exeDir string, st genState) error {
	data, err := json.MarshalIndent(st, "", "  ")
	if err != nil {
		return err
	}
	return os.WriteFile(statePath(exeDir), data, 0o644)
}

func main() {
	exe, err := os.Executable()
	if err != nil {
		fmt.Fprintln(os.Stderr, "无法定位自身路径：", err)
		os.Exit(1)
	}
	exeDir := filepath.Dir(exe)

	diagOpen(exeDir)
	diag("===== launchergen v%s 启动 exe=%s args=%v", version, exe, os.Args[1:])

	// 无界面模式：launchergen.exe <host> [port] [name]
	// 供命令行/脚本直接生成，完全绕开 WebView2 界面链路；不带参数时正常开图形界面。
	if len(os.Args) > 1 {
		if err := runCLI(exeDir, os.Args[1:]); err != nil {
			diag("CLI 生成失败: %v", err)
			fmt.Fprintln(os.Stderr, "生成失败："+err.Error())
			os.Exit(1)
		}
		return
	}

	app := appui.New(appui.Options{
		Title:     "DFOplayer 登录器配置生成器",
		Width:     680,
		Height:    660,
		WinWidth:  680,
		WinHeight: 660,
		Debug:     false,
		AppDir:    filepath.Join(os.Getenv("LOCALAPPDATA"), "DFO115US-LauncherGen"),
		UIVariant: appui.UiVariantLauncherGen,
		OnClosing: func() { diag("窗口关闭") },
	})

	registerHandlers(app, exeDir)
	diag("handlers 注册完成，进入消息循环")

	if err := app.Run(); err != nil {
		diag("界面异常退出: %v", err)
		fmt.Fprintln(os.Stderr, "界面异常退出：", err)
		os.Exit(1)
	}
	diag("正常退出")
}

// runCLI 无界面生成：把 host/port/name 加密写入 dfoconfig.dll 并打印结果。
// 生成逻辑与界面里的 generate 完全一致（同一个 WriteDistributedConfig）。
func runCLI(exeDir string, args []string) error {
	host := args[0]
	var port, name string
	if len(args) > 1 {
		port = args[1]
	}
	if len(args) > 2 {
		name = args[2]
	}
	addr, err := clientlogin.NormalizeServerAddr(host, port)
	if err != nil {
		return err
	}
	path, err := clientlogin.WriteDistributedConfig(exeDir, clientlogin.DistributedConfig{
		ServerAddr: addr,
		ServerName: strings.TrimSpace(name),
	})
	if err != nil {
		return err
	}
	st, err := os.Stat(path)
	if err != nil {
		return err
	}
	diag("CLI 生成成功 addr=%s path=%s size=%d", addr, path, st.Size())
	fmt.Printf("已生成：%s\n服务器地址：%s\n文件大小：%d 字节\n", path, addr, st.Size())
	return nil
}

// registerHandlers 只注册一条 JS→Go 通道。
//
// 为什么不是普通的 RPC：2026-10-18 实测，走 window.__dfolRpc 的请求里，
// 携带多个参数字段的 generate 整条到不了宿主（连点两次都没有任何宿主侧痕迹），
// 而同一次点击里发出的诊断日志、以及 init / windowClose 都能正常到达。
// 唯一被反复证明从不丢的是"method=jslog、params 只有一个字符串字段"这条通道。
// 因此界面所有意图都编码进它，宿主按 "ui|<op>|<rid>|<json载荷>" 分派；
// 回执由宿主用 Emit 推 ui.state / ui.reply（主启动器推送长任务结果走的就是 Emit）。
func registerHandlers(app *appui.App, exeDir string) {
	app.Handle("jslog", func(params json.RawMessage) (any, error) {
		var req struct {
			Msg string `json:"msg"`
		}
		if err := json.Unmarshal(params, &req); err != nil {
			return nil, err
		}
		parts := strings.SplitN(req.Msg, "|", 4)
		if len(parts) == 4 && parts[0] == "ui" {
			handleUI(app, exeDir, parts[1], parts[2], parts[3])
			return map[string]any{"ok": true}, nil
		}
		// 不带 ui| 前缀的按诊断日志记录
		diag("JS: %s", req.Msg)
		return map[string]any{"ok": true}, nil
	})
}

// handleUI 分派界面意图。op 取值：hello / save / gen / opendir / min / close。
func handleUI(app *appui.App, exeDir, op, ridStr, payload string) {
	switch op {
	case "hello":
		// 界面就绪：把上次填写的内容回填给它
		st := loadState(exeDir)
		diag("UI hello → 回填 host=%q port=%q name=%q", st.Host, st.Port, st.Name)
		app.Emit("ui.state", map[string]any{"host": st.Host, "port": st.Port, "name": st.Name})

	case "save":
		// 输入变化时自动记住填写内容
		var st genState
		if err := json.Unmarshal([]byte(payload), &st); err != nil {
			diag("UI save 载荷错误: %v", err)
			return
		}
		if st.Port == "" {
			st.Port = "8090"
		}
		if err := saveState(exeDir, st); err != nil {
			diag("UI save 失败: %v", err)
			return
		}
		diag("UI save ok host=%q port=%q name=%q", st.Host, st.Port, st.Name)

	case "gen":
		handleGen(app, exeDir, ridStr, payload)

	case "opendir":
		var req struct {
			Path string `json:"path"`
		}
		_ = json.Unmarshal([]byte(payload), &req)
		if err := openInExplorer(exeDir, req.Path); err != nil {
			diag("UI opendir 失败: %v", err)
			app.Emit("ui.notice", map[string]any{"ok": false, "error": err.Error()})
		}

	case "min":
		if f := app.Frame(); f != nil {
			f.Minimize()
		}

	case "close":
		if f := app.Frame(); f != nil {
			f.Close()
		}

	default:
		diag("UI 未知 op: %q", op)
	}
}

// handleGen 执行生成并把结果回执给界面。
func handleGen(app *appui.App, exeDir, ridStr, payload string) {
	rid, _ := strconv.ParseUint(ridStr, 10, 64)
	var req genState
	_ = json.Unmarshal([]byte(payload), &req)
	diag("UI gen 请求 host=%q port=%q name=%q rid=%d", req.Host, req.Port, req.Name, rid)

	// 顺手把这次的填写内容记住（生成本身失败也不影响"记住了"）
	_ = saveState(exeDir, req)

	reply := map[string]any{"rid": rid, "op": "gen", "ok": false}

	addr, err := clientlogin.NormalizeServerAddr(req.Host, req.Port)
	if err == nil {
		var path string
		if path, err = clientlogin.WriteDistributedConfig(exeDir, clientlogin.DistributedConfig{
			ServerAddr: addr,
			ServerName: strings.TrimSpace(req.Name),
		}); err == nil {
			var st os.FileInfo
			if st, err = os.Stat(path); err == nil {
				reply["ok"] = true
				reply["path"] = path
				reply["serverAddr"] = addr
				reply["sizeBytes"] = st.Size()
				diag("UI gen 成功 addr=%s path=%s size=%d", addr, path, st.Size())
			}
		}
	}
	// ok 为真当且仅当 err 为 nil，所以这里直接看 err 即可
	if err != nil {
		reply["error"] = err.Error()
		diag("UI gen 失败: %v", err)
	}
	app.Emit("ui.reply", reply)
}

// openInExplorer 在资源管理器里选中目标文件；目标不存在时打开 exeDir。
func openInExplorer(exeDir, target string) error {
	target = strings.TrimSpace(target)
	var cmd *exec.Cmd
	if target != "" {
		if _, err := os.Stat(target); err == nil {
			// /select, 需要原生路径分隔符
			cmd = exec.Command("explorer.exe", "/select,"+filepath.Clean(target))
		}
	}
	if cmd == nil {
		cmd = exec.Command("explorer.exe", exeDir)
	}
	// explorer 成功打开窗口也会返回非零退出码（它把窗口句柄结果当返回值），
	// 所以这里只看"进程能不能起得来"，不管退出码。
	if err := cmd.Start(); err != nil {
		return fmt.Errorf("打开资源管理器失败：%w", err)
	}
	_ = cmd.Process.Release()
	return nil
}
