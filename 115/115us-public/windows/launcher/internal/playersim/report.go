package playersim

// 报告渲染的小工具：字节/耗时格式、目录快照、半成品残留、源探测结论。
//
// 为什么单独放一个文件：报告是**给业主看的核心产物**（他要据此判断"能不能发"），
// 它的措辞与格式要能一眼看懂，所以与判定逻辑分开写，方便逐条对照。

import (
	"fmt"
	"os"
	"path/filepath"
	"sort"
	"strings"
	"time"

	"dfolauncher/internal/prebuilt"
)

// fmtBytes 把字节数写成人读的形态（与启动器日志里的 MB 口径一致：1024 进制）。
func fmtBytes(n int64) string {
	switch {
	case n <= 0:
		return "0 B"
	case n < 1024:
		return fmt.Sprintf("%d B", n)
	case n < 1024*1024:
		return fmt.Sprintf("%.1f KB", float64(n)/1024)
	case n < 1024*1024*1024:
		return fmt.Sprintf("%.1f MB", float64(n)/(1024*1024))
	default:
		return fmt.Sprintf("%.2f GB", float64(n)/(1024*1024*1024))
	}
}

// fmtDur 把耗时写成人读的形态（毫秒→秒→分秒）。
func fmtDur(d time.Duration) string {
	switch {
	case d < time.Second:
		return fmt.Sprintf("%dms", d.Milliseconds())
	case d < time.Minute:
		return fmt.Sprintf("%.1fs", d.Seconds())
	default:
		return fmt.Sprintf("%dm%02ds", int(d.Minutes()), int(d.Seconds())%60)
	}
}

// shortHash 只印 sha256 的前 16 位：报告里够用（完整值在清单里），也不至于把行撑爆。
func shortHash(s string) string {
	s = strings.TrimSpace(s)
	if s == "" {
		return "—"
	}
	if len(s) <= 16 {
		return s
	}
	return s[:16] + "…"
}

// snapshot 列出目录树里的文件（相对路径 + 大小），用于"补齐前/后"对照与残留判定。
//
// 只走被测目录（自检自己造的临时目录或业主指定的包根），不越界、不跟随符号链接。
func snapshot(root string) []string {
	var out []string
	if !isDir(root) {
		return out
	}
	_ = filepath.WalkDir(root, func(path string, d os.DirEntry, err error) error {
		if err != nil {
			return nil
		}
		if d.IsDir() {
			return nil
		}
		rel, relErr := filepath.Rel(root, path)
		if relErr != nil {
			return nil
		}
		size := int64(-1)
		if info, statErr := d.Info(); statErr == nil {
			size = info.Size()
		}
		out = append(out, fmt.Sprintf("%s\t%s", filepath.ToSlash(rel), fmtBytes(size)))
		return nil
	})
	sort.Strings(out)
	return out
}

// showTree 打印目录快照（最多 limit 行，其余折叠成一句"另有 N 个文件"）。
func showTree(s *scenario, tree []string, limit int) {
	for i, item := range tree {
		if i >= limit {
			s.line("  … 另有 %d 个文件", len(tree)-i)
			return
		}
		parts := strings.SplitN(item, "\t", 2)
		if len(parts) == 2 {
			s.line("    %s（%s）", parts[0], parts[1])
			continue
		}
		s.line("    %s", item)
	}
}

// residue 找出"半成品"：下载中的 *.part、下载完没清掉的 *.zip、存储租约 *.admin-guard。
//
// 这些都不该在一次失败的补齐之后留下来 —— 留着会让"缺件"变成"看起来有件"。
func residue(root string) []string {
	var out []string
	if !isDir(root) {
		return out
	}
	_ = filepath.WalkDir(root, func(path string, d os.DirEntry, err error) error {
		if err != nil || d.IsDir() {
			return nil
		}
		name := strings.ToLower(d.Name())
		switch {
		case strings.HasSuffix(name, ".part"),
			strings.HasSuffix(name, ".zip"),
			strings.HasSuffix(name, ".admin-guard"):
			rel, relErr := filepath.Rel(root, path)
			if relErr == nil {
				out = append(out, filepath.ToSlash(rel))
			}
		}
		return nil
	})
	sort.Strings(out)
	return out
}

// residueText 把残留渲染成一句话（没有残留时明说"无"）。
func residueText(root string) string {
	r := residue(root)
	if len(r) == 0 {
		return "无"
	}
	return "有：" + strings.Join(r, "、")
}

// sameSet 报告两次快照是否一致（用于"失败之后什么都没多出来"）。
func sameSet(a, b []string) bool {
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

// reportProbe 打印一个源的预探测结论（清单可用？清单里有没有我们要的两个包？）。
func reportProbe(s *scenario, prefix string, p *probeResult) {
	if p == nil {
		s.line("%s：未探测", prefix)
		return
	}
	if p.Err != nil {
		s.line("%s：取不到清单 —— %v", prefix, p.Err)
		return
	}
	names := make([]string, 0, len(p.Packages))
	for _, pkg := range p.Packages {
		names = append(names, pkg.Name)
	}
	s.line("%s：清单可用（%d 个包）%s", prefix, len(p.Packages), probeHasText(names))
}

// probeHasText 点明"清单里有没有服务端程序包与配置包"——这两个才是启动链要的东西。
//
// 包名取自 internal/prebuilt 的常量（那两个名字只有一处定义），免得清单里叫法变了这里还印旧名。
func probeHasText(names []string) string {
	has := func(want string) string {
		for _, n := range names {
			if n == want {
				return "有"
			}
		}
		return "没有"
	}
	return fmt.Sprintf("；%s=%s，%s=%s",
		prebuilt.ServerBinPackage, has(prebuilt.ServerBinPackage),
		prebuilt.ConfigsPackage, has(prebuilt.ConfigsPackage))
}
