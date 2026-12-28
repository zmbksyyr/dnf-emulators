// Package packroot 决定启动器使用哪个目录当"整合包根"。
//
// ★ 2026-10-05 业主明确指令：启动器**不再去找整合包** —— 包根的唯一来源就是**启动器 exe 所在目录**。
//
// 为什么要把它单独成一个包：以前那条链（exe 向上找含 server/ 与 tools/ 的目录 → 再退回
// "%LOCALAPPDATA%\DFO115US\root.txt 里上次记住的整合包目录"）会让"只发一个 exe"彻底失效。
// 业主现场的复现：把 exe 单独放进空目录 C:\115us 启动，界面显示"环境就绪"，日志却在清理
// C:\Game\dof\115us\115\server\work\dfo-lan\runtime\roles_persist_… 与 server\runtime\pvf-cache\*.pvfc，
// 而那个空目录里**一个文件都没生成**（连 launcher.settings.json 都没有）—— 用的就是 root.txt 里
// 记着的那份别的整合包。业主机器上放着好几份包，于是永远用别人那份；发到玩家机器上则会误用旧包。
//
// 所以这里只剩两条规则：
//
//  1. **显式指定优先**（命令行 --root / 环境变量 DFO_ROOT）—— 自检、验收与脚本要能钉死目录；
//     这是"明确要求"，不是"发现"。
//  2. 否则一律用**exe 所在目录**；连自身路径都取不到（极少见）时退回当前工作目录，
//     由调用方把这件事写进日志（绝不退回去扫别的目录）。
package packroot

import (
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"strings"
)

// 包根来源（写进启动日志的那一句就是它，见 cmd/launcher 的"使用的整合包：…（…）"）。
const (
	// SourceExeDir：包根 = 启动器 exe 所在目录（正常路径，唯一来源）。
	SourceExeDir = "启动器所在目录"
	// SourceRootFlag：包根由命令行 --root 显式指定。
	SourceRootFlag = "--root 指定"
	// SourceEnvRoot：包根由环境变量 DFO_ROOT 显式指定（自检/自动化用）。
	SourceEnvRoot = "环境变量 DFO_ROOT 指定"
	// SourceCwd：取不到 exe 自身路径时的兜底（当前工作目录），调用方必须写进日志。
	SourceCwd = "当前工作目录（未能确定启动器自身位置）"
	// SourceExplicit：显式指定但调用方没给出更具体的说法。
	SourceExplicit = "显式指定"
)

// Override 是一次"显式指定"的包根（命令行 --root 优先于环境变量 DFO_ROOT）。
type Override struct {
	Path   string
	Source string
}

// Root 是本次进程使用的包根与它的来源。
type Root struct {
	Path   string
	Source string
}

// Resolve 按上面两条规则定出包根。
//
// exePath 是启动器自身路径（通常来自 os.Executable()；取不到时传空串）。
// override.Path 非空表示显式指定（必须是已存在的目录，否则报错 —— 脚本写错目录时要当场知道）。
func Resolve(exePath string, override Override) (Root, error) {
	if p := strings.TrimSpace(override.Path); p != "" {
		abs, err := filepath.Abs(p)
		if err != nil {
			return Root{}, fmt.Errorf("显式指定的整合包目录不可用：%s（%v）", p, err)
		}
		abs = filepath.Clean(abs)
		if !isDir(abs) {
			return Root{}, fmt.Errorf("显式指定的整合包目录不存在：%s", abs)
		}
		src := strings.TrimSpace(override.Source)
		if src == "" {
			src = SourceExplicit
		}
		return Root{Path: abs, Source: src}, nil
	}

	if p := strings.TrimSpace(exePath); p != "" {
		abs, err := filepath.Abs(p)
		if err == nil {
			if dir := filepath.Dir(filepath.Clean(abs)); isDir(dir) {
				return Root{Path: dir, Source: SourceExeDir}, nil
			}
		}
	}

	// 极少见：exe 自身路径取不到、或它所在目录已经不在了。退回当前工作目录并**如实写明**，
	// 不再去扫别处（那正是这次要根除的行为）。
	cwd, err := os.Getwd()
	if err != nil || strings.TrimSpace(cwd) == "" {
		return Root{}, errors.New("无法确定整合包目录：既取不到启动器自身位置，也取不到当前工作目录")
	}
	if abs, err := filepath.Abs(cwd); err == nil {
		cwd = abs
	}
	return Root{Path: filepath.Clean(cwd), Source: SourceCwd}, nil
}

// LogLine 返回启动日志最前面那一行的正文（业主口径：必须能一眼看出这次用的是哪个包根）。
func (r Root) LogLine() string {
	if r.Path == "" {
		return "使用的整合包：（无法确定）"
	}
	src := strings.TrimSpace(r.Source)
	if src == "" {
		src = SourceExplicit
	}
	return fmt.Sprintf("使用的整合包：%s（%s）", r.Path, src)
}

// NotWritableHint 是"包根不可写"时给玩家的可执行出路（业主口径的中文报错原文）。
const NotWritableHint = "请把启动器放到可写目录（例如桌面或新建文件夹）后再运行"

// probeWrite 是"这个目录能不能写"的探针。留成变量是为了让测试能稳定复现"不可写目录"：
// Windows 上给目录加只读位并不阻止写入，而组策略/ACL 又依赖运行账户，用注入点最稳。
var probeWrite = func(dir string) error {
	f, err := os.CreateTemp(dir, ".dfolauncher-write-probe-*")
	if err != nil {
		return err
	}
	name := f.Name()
	_ = f.Close()
	return os.Remove(name)
}

// CheckWritable 检查包根能不能写（启动器要把服务端程序、配置与设置都写在这里）。
//
// 为什么必须**明确报错**而不是悄悄换目录：exe 放在 C:\Program Files\ 这类地方时，
// 静默改用别的目录就等于又回到"用别人那份整合包"的老问题上（业主 2026-10-05 明确禁止）。
func CheckWritable(dir string) error {
	if strings.TrimSpace(dir) == "" {
		return fmt.Errorf("无法确定整合包目录（启动器所在目录不可用）\n%s", NotWritableHint)
	}
	if !isDir(dir) {
		return fmt.Errorf("整合包目录不可用：%s\n%s", dir, NotWritableHint)
	}
	if err := probeWrite(dir); err != nil {
		return fmt.Errorf("整合包目录不可写：%s（%v）\n%s", dir, err, NotWritableHint)
	}
	return nil
}

func isDir(p string) bool {
	st, err := os.Stat(p)
	return err == nil && st.IsDir()
}
