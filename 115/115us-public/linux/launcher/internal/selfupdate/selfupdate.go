// Package selfupdate 实现启动器自身的更新（v1.2，用户确认的"包根例外"）。
//
// 分发方式：独立发布仓库根目录提供
//
//	version.json     —— 版本清单（本文件自动生成，version 取自代码常量）
//	exe（见清单 exe_url，当前为 DFO-115US单机一键启动器.exe）—— 最新产物
//
// 通过 GitLab raw 直链匿名读取（公开仓库无需任何账号）。
//
// 产物文件名以清单的 exe_url 为权威（历史上有过改名：DFOLauncher.exe → DFO-115US单机一键启动器.exe），
// 本包不假设任何固定名字：下载地址取自清单，替换目标就是**当前正在运行的这个 exe**。
//
// 替换策略（Windows 事实）：运行中的 exe **允许重命名、不允许覆盖/删除**，
// 因此采用"重命名法"：旧 exe → <exe>.old → 新 exe 放到原位；
// 临时文件由下次启动时清理（CleanupOld）。
package selfupdate

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/http"
	"os"
	"os/exec"
	"path/filepath"
	"strconv"
	"strings"
	"time"

	"dfolauncher/internal/config"
	"dfolauncher/internal/nethealth"
	"dfolauncher/internal/update"
)

// DefaultEndpoint 是启动器自身的默认发布仓库（**唯一源**）。
// ⚠️ 与 internal/config 的缺省值保持一致（有防漂移测试），改动时两处同步。
const DefaultEndpoint = "https://gitgud.io/yh9/115us-dfolauncher"

// DefaultBranch 是发布分支（raw 直链使用）。
const DefaultBranch = "master"

// Manifest 对应发布仓库根目录的 version.json。
//
// 字段以**实际读到的清单**为准：本结构体不声明 mandatory（历史版本声明过但从未被任何代码
// 读取，2026-10-04 按用户决策删除）—— 清单里多出的未知字段一律忽略，这是刻意的向前兼容。
type Manifest struct {
	Version   string `json:"version"`
	ExeURL    string `json:"exe_url"` // 相对仓库路径（自动补全 raw 直链）或绝对 URL
	ExeSize   int64  `json:"exe_size"`
	ExeSHA256 string `json:"exe_sha256"`
	Notes     string `json:"notes"`
}

// Status 是一次"检查启动器更新"的结果。
type Status struct {
	Current   string `json:"current"`
	Latest    string `json:"latest"`
	HasUpdate bool   `json:"has_update"`
	Notes     string `json:"notes"`
	Size      int64  `json:"size"`
	Endpoint  string `json:"endpoint"`

	// SameVersionDifferentBytes 表示"版本号没变、但发布件内容变了"（同一版本号重新打包）。
	// 单独报出来让调用方/界面能说清"为什么版本一样却提示更新"。
	SameVersionDifferentBytes bool `json:"same_version_different_bytes"`

	// Manifest 是原始版本清单（供 Apply 使用，不传给界面）
	Manifest Manifest `json:"-"`
}

// rawURL 构造 GitLab raw 直链。
func rawURL(endpoint, branch, path string) string {
	base := strings.TrimRight(strings.TrimSpace(endpoint), "/")
	if branch == "" {
		branch = DefaultBranch
	}
	return base + "/-/raw/" + branch + "/" + strings.TrimLeft(path, "/")
}

// RawURL 导出 rawURL 供其他包复用（例如从同一个发布仓库拉 tools 依赖包）。
func RawURL(endpoint, branch, path string) string {
	return rawURL(endpoint, branch, path)
}

// Check 拉取 version.json 并与当前版本比较。
//
// 只打这一个源：业主 2026-10-07 已移除"自动回退备用源"（CheckWithFallback 已删除）。
// 取不到就如实返回错误，由调用方展示与重试，绝不静默换源。
func Check(ctx context.Context, endpoint, branch, currentVersion string) (Status, error) {
	return check(ctx, endpoint, branch, currentVersion, "", nil)
}

// CheckExe 与 Check 相同，但额外传入当前正在运行的 exe 路径：
// 版本号相等时，若清单里的 exe_sha256 与本地 exe 的实际哈希不同（同一版本号重新打包），
// 也判定有更新 —— 否则重打包的修复永远到不了存量玩家（v1.8.0 三轮重打包的教训）。
// exePath 为空或读不到时退化为纯版本号比较（与 Check 一致）。
func CheckExe(ctx context.Context, endpoint, branch, exePath, currentVersion string) (Status, error) {
	localSHA := ""
	if exePath != "" {
		if sum, err := update.FileSHA256(exePath); err == nil {
			localSHA = sum
		}
	}
	return check(ctx, endpoint, branch, currentVersion, localSHA, nil)
}

// check 是 Check/CheckExe 的实现。
//
// localSHA 为本地 exe 的内容哈希（可为空：空时只做版本号比较）；
// attempt 为非 nil 时用它替换"拉这个源的清单"这一步（单测注入点，用来构造 404 之类的响应）。
func check(ctx context.Context, endpoint, branch, currentVersion, localSHA string,
	attempt func(ctx context.Context, endpoint, branch string) (Manifest, error)) (Status, error) {

	st := Status{Current: currentVersion, Endpoint: endpoint}
	if strings.TrimSpace(endpoint) == "" {
		endpoint = DefaultEndpoint
		st.Endpoint = endpoint
	}
	branch = strings.TrimSpace(branch)
	if branch == "" {
		branch = DefaultBranch
	}
	if attempt == nil {
		attempt = fetchManifest
	}
	m, err := attempt(ctx, endpoint, branch)
	if err != nil {
		return st, err
	}
	return applyManifest(st, m, currentVersion, localSHA), nil
}

// fetchManifest 拉一个源的 version.json 并解析（只打这一个源）。
func fetchManifest(ctx context.Context, endpoint, branch string) (Manifest, error) {
	url := rawURL(endpoint, branch, "version.json")
	req, err := http.NewRequestWithContext(ctx, http.MethodGet, url, nil)
	if err != nil {
		return Manifest{}, err
	}
	client := nethealth.Client(30 * time.Second)
	resp, err := client.Do(req)
	if err != nil {
		// 直连失败：尝试 Windows 系统代理一次（与 update 链同一条兜底）。
		// 启动器自身更新在国外 GitLab 上，玩家机器直连不稳但常有系统代理可用；
		// 少了这一步，自更新检查会在"直连被限、系统代理可用"的机器上白失败。
		if proxyResp, proxyErr := update.ProxyFallbackDo(ctx, req, 30*time.Second); proxyErr == nil {
			resp = proxyResp
		} else if !errors.Is(proxyErr, update.ErrNoSystemProxy) {
			return Manifest{}, fmt.Errorf("无法连接更新源：%w（系统代理重试亦失败：%v）", err, proxyErr)
		} else {
			return Manifest{}, fmt.Errorf("无法连接更新源：%w", err)
		}
	}
	defer resp.Body.Close()
	// 先连正文一起读进来（上限 4MB）：非 2xx 时要靠它认出"这是限流"还是"被拒绝"
	//（GitHub 的配额用尽与二级限流文案不同），报错口径与更新页一致（见 update.HTTPFailureError）。
	data, readErr := io.ReadAll(io.LimitReader(resp.Body, 4<<20))
	if resp.StatusCode != http.StatusOK {
		if resp.StatusCode == http.StatusNotFound {
			return Manifest{}, fmt.Errorf("该源上没有版本清单 version.json（HTTP 404：%s）", url)
		}
		return Manifest{}, fmt.Errorf("获取版本清单失败：%w",
			update.HTTPFailureError(url, resp, data))
	}
	if readErr != nil {
		return Manifest{}, readErr
	}
	data = config.TrimBOM(data)

	var m Manifest
	if err := json.Unmarshal(data, &m); err != nil {
		return Manifest{}, fmt.Errorf("版本清单格式错误：%w", err)
	}
	if m.Version == "" {
		return Manifest{}, fmt.Errorf("版本清单缺少 version 字段")
	}
	return m, nil
}

// applyManifest 把清单里的版本信息填进 Status。
//
// localSHA 为本地 exe 的内容哈希（可为空）。版本号相等但发布件哈希不同（同一版本号
// 重新打包）也算有更新 —— 这是 v1.8.0 三轮重打包后存量玩家收不到修复的教训：
// 只比版本号的话，重打包的修复永远到不了已装同版本号的机器。
func applyManifest(st Status, m Manifest, currentVersion, localSHA string) Status {
	st.Latest = m.Version
	st.Notes = m.Notes
	st.Size = m.ExeSize
	versionNewer := CompareVersions(m.Version, currentVersion) > 0
	st.SameVersionDifferentBytes = !versionNewer && m.Version == currentVersion &&
		m.ExeSHA256 != "" && localSHA != "" && !strings.EqualFold(m.ExeSHA256, localSHA)
	st.HasUpdate = versionNewer || st.SameVersionDifferentBytes
	st.Manifest = m
	return st
}

// Apply 下载清单中的新版本并替换当前程序。
// 返回新程序的临时路径信息由调用方决定是否重启（见 StartNew）。
//
// 只从清单所在的那一个源下载：业主 2026-10-07 已移除"exe 取不到就改用备用源重下"
// （ApplyWithFallback 已删除）。取不到就如实返回错误 —— 不会出现"清单来自主源、字节来自
// 另一个源"的混合产物。
func Apply(ctx context.Context, endpoint, branch string, m Manifest, exePath string, onProgress func(done, total int64)) error {
	url := strings.TrimSpace(m.ExeURL)
	if url == "" {
		// 清单没写 exe_url：按"当前运行的这个程序叫什么，发布仓库里就叫什么"兜底，
		// 而不是写死历史文件名（产物名改过一次：DFOLauncher.exe → DFO-115US单机一键启动器.exe）。
		url = filepath.Base(exePath)
	}
	// 绝对 URL 的语义是"发布方点名了地址"：不再改写它（否则等于无视清单）。
	if !strings.Contains(url, "://") {
		url = rawURL(endpoint, branch, url)
	}
	// 临时文件名由**当前 exe 路径**派生，不再用固定的 DFOLauncher.*.exe：
	// 同一目录里放两个变体（正式版 + -dev 开发版）时，固定名会互相踩掉对方的临时文件。
	newPath := newTempPath(exePath)
	oldPath := oldTempPath(exePath)

	dl := update.NewDownloader()
	dl.Progress = onProgress
	if err := dl.Fetch(ctx, url, newPath, m.ExeSHA256, m.ExeSize); err != nil {
		return err
	}

	_ = os.Remove(oldPath) // 清理可能的残留

	if err := os.Rename(exePath, oldPath); err != nil {
		_ = os.Remove(newPath)
		return fmt.Errorf("重命名旧程序失败：%w", err)
	}
	if err := os.Rename(newPath, exePath); err != nil {
		// 回滚：把旧程序搬回原位。**回滚本身也可能失败**（例如同一个占用者挡住了这次改名），
		// 那就必须如实说出来并给出旧程序的落点 —— 否则用户看到"已回滚"却一个能启动的
		// 程序都没有，只能自己猜。以前这里的错误被丢弃、文案还写死"已回滚"。
		if rbErr := os.Rename(oldPath, exePath); rbErr != nil {
			return fmt.Errorf("放置新程序失败，且回滚也失败：%v / %v\n"+
				"旧程序仍在：%s（可手动改名为原文件名后重新启动）", err, rbErr, oldPath)
		}
		_ = os.Remove(newPath)
		return fmt.Errorf("放置新程序失败（已回滚，程序仍是原来的版本）：%w", err)
	}
	return nil
}

// newTempPath / oldTempPath 是自更新用到的两个临时路径（下载目标 / 旧程序备份）。
//
// Windows 事实：正在运行的 exe 允许**重命名**、不允许覆盖或删除，所以替换只能是
// "旧→.old、新→原位"两步，且 .old 要等下次启动（进程已退出）才能删除。
func newTempPath(exePath string) string { return exePath + ".new" }
func oldTempPath(exePath string) string { return exePath + ".old" }

// legacyTempNames 是历史版本用过的**固定**临时文件名（当时产物叫 DFOLauncher.exe）。
// 老玩家机器上可能残留这些文件，启动清理时一并删掉，避免包根越攒越多。
var legacyTempNames = []string{"DFOLauncher.old.exe", "DFOLauncher.new.exe"}

// CleanupOld 删除自更新遗留的临时文件（启动时调用）。返回是否真的清掉了东西。
//
// 清理范围：<exe>.old（上一版程序）、<exe>.new 与 <exe>.new.part（上次下载/替换的残留，
// 只可能是失败留下的，成功的话早已改名到原位）、以及历史固定名残留。
// 任何一步失败都忽略 —— 清理是尽力而为，不该拦住启动。
func CleanupOld(exePath string) bool {
	removed := false
	for _, p := range []string{
		oldTempPath(exePath),
		newTempPath(exePath),
		newTempPath(exePath) + ".part",
	} {
		if err := os.Remove(p); err == nil {
			removed = true
		}
	}
	dir := filepath.Dir(exePath)
	for _, name := range legacyTempNames {
		if err := os.Remove(filepath.Join(dir, name)); err == nil {
			removed = true
		}
	}
	return removed
}

// StartNew 启动（已替换好的）程序；调用方随后应结束当前进程。
func StartNew(exePath string) error {
	// 不隐藏：目标就是启动器自身（windowsgui 子系统，没有控制台）。
	cmd := exec.Command(exePath)
	cmd.Dir = filepath.Dir(exePath)
	return cmd.Start()
}

// CompareVersions 比较两个版本号：a>b 返回 1，a<b 返回 -1，相等 0。
// 支持 "1.2.3"、"v1.2.3" 与 "1.2.3-beta4"；预发布版本小于同号正式版本。
func CompareVersions(a, b string) int {
	am, ap := splitVersion(a)
	bm, bp := splitVersion(b)
	for i := 0; i < 3; i++ {
		if am[i] != bm[i] {
			if am[i] > bm[i] {
				return 1
			}
			return -1
		}
	}
	switch {
	case ap == "" && bp == "":
		return 0
	case ap == "":
		return 1 // a 正式 > b 预发布
	case bp == "":
		return -1
	}
	return comparePre(ap, bp)
}

func splitVersion(v string) ([3]int, string) {
	v = strings.TrimPrefix(strings.TrimSpace(v), "v")
	main, pre := v, ""
	if i := strings.IndexAny(v, "-+"); i >= 0 {
		main, pre = v[:i], v[i+1:]
	}
	var nums [3]int
	parts := strings.SplitN(main, ".", 3)
	for i := 0; i < len(parts) && i < 3; i++ {
		n, _ := strconv.Atoi(strings.TrimFunc(parts[i], func(r rune) bool { return r < '0' || r > '9' }))
		nums[i] = n
	}
	return nums, strings.ToLower(strings.TrimSpace(pre))
}

// comparePre 比较预发布段（如 beta2 vs beta10）：字母前缀相等时按数字比较。
func comparePre(a, b string) int {
	pa, na := splitPre(a)
	pb, nb := splitPre(b)
	if pa != pb {
		if pa < pb {
			return -1
		}
		return 1
	}
	switch {
	case na == nb:
		return 0
	case na > nb:
		return 1
	default:
		return -1
	}
}

func splitPre(s string) (string, int) {
	i := len(s)
	for j, r := range s {
		if r >= '0' && r <= '9' {
			i = j
			break
		}
	}
	prefix := s[:i]
	n, _ := strconv.Atoi(strings.TrimFunc(s[i:], func(r rune) bool { return r < '0' || r > '9' }))
	return prefix, n
}
