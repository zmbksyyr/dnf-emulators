// Package embedded 把「服务端启动就必需、但与程序本体无关的小文件」嵌进启动器 exe 里。
//
// 2026-10-05 业主口径（原话：「你就不能把这两个东西打包进 exe 吗？」）：
//
//	① server/work/dfo-lan/cmd/wireprobe/testdata/** —— 网关命令行用 -select-probe-config /
//	   -town-entry-probe 点名的那些 JSON。它们既不在 server-bin 里、也不在 server-configs 里，
//	   于是「空目录 + 一个 exe」从零拉取之后，网关一起来就退出（现场见
//	   runtime/roles_..._next37/gateway.err 最后一行）。
//	   **这一批不是整份抄**：只抄服务端非测试代码点名的四份（三份探针 JSON + login-normal22.bin，
//	   见 manifest.go 的收哪些文件与 TestEmbeddedTestdataSetIsRuntimeOnly）。同目录里那些
//	   只有 `go test` 用得着的捕获件（`--help` 文本、配置转储、143 KB 的层表样本）一律不嵌 ——
//	   它们跟着服务端参数集重生成，嵌进来就是每次启动一条消不掉的"与内置版本不同"。
//	② server/work/dfo-lan/configs/** —— 服务端 profile 与网关命令行引用的全部策略/目录 JSON。
//	   原先由 server-configs 包单独下载（约 0.67 MB 的那份已经过期：next37 档要用的
//	   channel.local35.json / inventory.current37.json / itemshop-candidate.json 它都没有）。
//
// 嵌入内容与**当前发布包**逐字节一致：来源是 server 仓库的
// server/work/dfo-lan/{configs,cmd/wireprobe/testdata}，发布时按上面 ① 的范围复制到本包的
// files/ 下（复制方式见 manifest.go 的 sha256 清单与 SourceBaseline，漂移由 embedded_test.go 的
//  TestManifestMatchesEmbedded 点名报出来）。
//
// 落地规则（业主明确要求，release.go 实现）：
//   - 只写**不存在**的文件；已存在的一律不动（玩家/我们改过的 configs 不能被抹掉）；
//   - 已存在且内容与内置一致 → 零写入（不刷 mtime）；
//   - 已存在但内容不同 → 保持现有文件；调用方在**启动路径**上只打一行汇总（内置快照冻在 exe 里、
//     盘上那份跟着服务端源码走，逐文件刷屏永远追不平，业主 2026-10-13 定口径），逐份明细留给
//     --selfcheck 与 --release-embedded 这两条显式动作；
//   - 幂等 + 并发安全：先写同目录临时文件再原子改名，快速重复启动不会互相踩。
package embedded

import (
	"bytes"
	"embed"
	"io/fs"
	"os"
	"path/filepath"
	"sort"
	"strings"
)

// files 是嵌入根。`all:` 前缀让以 `_` / `.` 开头的文件也一并嵌入（配置目录里将来出现
// `_draft.json` 这类文件时不会静默丢失）；纯静态资源，没有别的作用。
//
//go:embed all:files
var files embed.FS

// root 是嵌入树里对应「包根」的那一层。
const root = "files"

// RelUnderPackRoot 是内嵌内容在**整合包根**下的落点前缀：server/。
//
// 内嵌树自身是 `work/dfo-lan/…`（= 发布清单里两个预编译包的 target 相对形式），
// 所以包根下的完整落点是 `<包根>\server\work\dfo-lan\{configs,cmd\wireprobe\testdata}\…`，
// 与 server-bin / server-configs 解压出来的位置逐字一致。调用方直接用这个常量拼，
// 别各自写一遍字符串。
const RelUnderPackRoot = "server"

// PackPath 返回某个内嵌条目（embedded 根相对）在包根下的完整落点。
func PackPath(packRoot, rel string) string {
	return filepath.Join(packRoot, RelUnderPackRoot, filepath.FromSlash(rel))
}

// RelFromPackPath 把**包根相对路径**（例如 prebuilt 的
// `server/work/dfo-lan/configs/pvf-default.json`）换成 embedded 根相对路径
// （`work/dfo-lan/configs/pvf-default.json`）。
func RelFromPackPath(packRel string) string {
	return strings.TrimPrefix(filepath.ToSlash(packRel), RelUnderPackRoot+"/")
}

// Has 报告内嵌树里是否存在某个 embedded 根相对路径（正斜杠）。
func Has(rel string) bool {
	f, err := FS().Open(rel)
	if err != nil {
		return false
	}
	defer f.Close()
	info, err := f.Stat()
	return err == nil && !info.IsDir()
}

// Drift 逐文件核对"内嵌内容"与"包根盘上那份"，返回不一致的包根相对路径。
//
// 用途：自检里的「内置资源与本地是否一致」那一项。它**只读**、零网络：
//   - 盘上没有该文件      → 记为不一致（下一步由"按需释放"补上）；
//   - 盘上有但内容不同    → 记为不一致（**不会**被释放覆盖：释放只写缺失的文件，
//     这是"玩家/我们改过的 configs 不能被抹掉"的代价，所以自检要如实报出来）。
//
// 行尾不算差异（见 release.go 的 sameTextIgnoringLineEndings）：内嵌件是 LF，而盘上那份可能
// 来自整包解压/git 检出（CRLF）—— 同一份配置不该因为行尾被自检报成"与内置不一致"。
func Drift(packRoot string) []string {
	var out []string
	_ = fs.WalkDir(FS(), ".", func(rel string, d fs.DirEntry, err error) error {
		if err != nil || d.IsDir() {
			return nil
		}
		want, readErr := fs.ReadFile(FS(), rel)
		if readErr != nil {
			return nil
		}
		full := PackPath(packRoot, rel)
		got, diskErr := os.ReadFile(full)
		if diskErr != nil || !(bytes.Equal(got, want) || sameTextIgnoringLineEndings(rel, full, want)) {
			out = append(out, RelUnderPackRoot+"/"+rel)
		}
		return nil
	})
	sort.Strings(out)
	return out
}

// FS 返回以**包根为根**的只读文件树（去掉 `files/` 前缀）：
// `configs/pvf-default.json`、`cmd/wireprobe/testdata/select-world-probe.json` …
func FS() fs.FS {
	sub, err := fs.Sub(files, root)
	if err != nil {
		// fs.Sub 只在路径非法时报错，而这里的路径是编译期常量：真出错说明构建被改坏了。
		panic("embedded: 内嵌文件树不可用：" + err.Error())
	}
	return sub
}

// Count 返回内嵌条目数（只统计普通文件），用于启动日志与自检报告。
func Count() int {
	n := 0
	_ = fs.WalkDir(FS(), ".", func(_ string, d fs.DirEntry, err error) error {
		if err != nil {
			return err
		}
		if !d.IsDir() {
			n++
		}
		return nil
	})
	return n
}

// TotalBytes 返回内嵌内容的总字节数（用于日志里说清「内置了多少」）。
func TotalBytes() int64 {
	var total int64
	_ = fs.WalkDir(FS(), ".", func(_ string, d fs.DirEntry, err error) error {
		if err != nil {
			return err
		}
		if d.IsDir() {
			return nil
		}
		info, err := d.Info()
		if err != nil {
			return err
		}
		total += info.Size()
		return nil
	})
	return total
}
