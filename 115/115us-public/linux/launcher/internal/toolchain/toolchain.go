// Package toolchain 按依赖清单（发布仓库的 tools/manifest.json）把运行时包补齐到整合包里。
//
// 当前主要用途（2026-10-05 业主硬性要求"玩家环境绝不编译"）：整合包里的
// `server/work/dfo-lan/bin/` 与 `*.exe` 都被 .gitignore 排除，从 git 走的分发包**不带**
// 服务端程序与会话编排 CLI；本包负责把发布仓库的预编译包 server-bin（服务端程序 + Go 编排
// CLI + WFP 探针，约 23 MB）下载、校验 sha256、解压到位 —— 这条路完全不需要 Go 工具链。
//
// 历史用途（仍在清单里，但不在启动链上）：整合包（如 115us-pack）为了体积把 tools/ 下的
// Go 环境去掉了，缺 Go 时可以从同一份清单拉回 Go 工具链与依赖缓存，供**显式**的
// `--source-build` 这类开发者动作使用；启动器不再为"缺程序"就地编译。
//
// 与 serverbuild 的分工：本包只负责"把文件下下来放对位置"，怎么编译由 serverbuild 决定。
//
// 源（业主 2026-10-07 定稿）：只有**一个**源，缺省是 gitgud.io/fuckworld/115 @ main
// （config.ReleaseSource）。以前那套"主源失败 → 自动回退服务端侧备用源 RicardoLz/115"的机制
// 已按要求整体删除：源取不到就如实报错（说清是哪个源、怎么失败的、下一步能做什么），
// 绝不静默换源，也不会把两个源的清单/字节混在一轮里。
//
// 大包的分片回退（2026-10-05 新增）：依赖缓存包 tools-gopath-mod.zip 已涨到 65,731,473 B，
// 单次 git push 会被远端断开，发布源于是只存它的分片（<url>.part01 …，两位补零，上限 16 片）、
// 成品不入库。取整包失败时自动按名称顺序取分片、拼接，并按清单的 size+sha256 校验后才解压
// （见 shard.go）—— 分片只服务 ensure/build 这些**显式**路径，「开始游戏」那条路不碰它。
// 注意：这里的"回退"是**同一个源的整包 → 同一个源的分片**，与"换源"无关。
package toolchain

import (
	"archive/zip"
	"context"
	"encoding/json"
	"fmt"
	"io"
	"net/http"
	"os"
	"path/filepath"
	"strings"
	"time"

	"dfolauncher/internal/config"
	"dfolauncher/internal/logbus"
	"dfolauncher/internal/nethealth"
	"dfolauncher/internal/selfupdate"
	"dfolauncher/internal/sources"
	"dfolauncher/internal/update"
)

// ManifestRel 是依赖清单在启动器发布仓库里的路径。
const ManifestRel = "tools/manifest.json"

// Package 是一个可下载的依赖包。
type Package struct {
	Name   string `json:"name"`
	URL    string `json:"url"` // 相对发布仓库的路径
	Size   int64  `json:"size"`
	SHA256 string `json:"sha256"`
	Files  int    `json:"files"`
	// Check 是整合包根目录下的相对路径：存在即视为该包已就位。
	Check string `json:"check"`
	// Target 是解压根目录（相对整合包根）；为空时按 "tools" 处理。
	// 工具链解到 tools/，服务端源码则要解到 server/work/dfo-lan/。
	Target string `json:"target"`
	Note   string `json:"note"`
}

// Manifest 是发布仓库 tools/manifest.json 的内容。
type Manifest struct {
	Schema   int       `json:"schema"`
	Note     string    `json:"note"`
	Packages []Package `json:"packages"`
}

// FetchManifest 从指定的发布仓库（**一个**源）拉取依赖清单。
//
// 只打这一个源：现在只有一个源（见 config.ReleaseSource），取不到就由调用方如实报错。
func FetchManifest(ctx context.Context, endpoint, branch string) (*Manifest, error) {
	url := selfupdate.RawURL(endpoint, branch, ManifestRel)
	req, err := http.NewRequestWithContext(ctx, http.MethodGet, url, nil)
	if err != nil {
		return nil, err
	}
	client := nethealth.Client(60 * time.Second)
	resp, err := client.Do(req)
	if err != nil {
		return nil, fmt.Errorf("无法连接发布仓库：%w", err)
	}
	defer resp.Body.Close()
	if resp.StatusCode != http.StatusOK {
		// 人话文案（2026-10-05 业主口径：不许裸 HTTP 404）：404 的常见原因就是"这个源上
		// 没有 tools/manifest.json" —— 分支不存在，或该源还没发布这份清单。
		return nil, fmt.Errorf("当前源上没有依赖清单 %s（HTTP %d：可能是分支不存在，或该源还没发布这份清单）：%s",
			ManifestRel, resp.StatusCode, url)
	}
	data, err := io.ReadAll(io.LimitReader(resp.Body, 1<<20))
	if err != nil {
		return nil, err
	}
	var m Manifest
	if err := json.Unmarshal(data, &m); err != nil {
		return nil, fmt.Errorf("依赖清单格式错误：%w", err)
	}
	if len(m.Packages) == 0 {
		return nil, fmt.Errorf("依赖清单为空：%s", url)
	}
	return &m, nil
}

// releaseSource 解析"发布仓库**唯一**源"（缺省来自 config，见其注释）。
//
// 为什么四个取源入口（Inspect / Ensure / EnsurePackages(Force) / prebuilt）都走这里：
// 源语义必须只有一份 —— 分散写的话，某一条路径读错了源，玩家就会在那条路径上取到别的东西。
func releaseSource(root string) sources.Source {
	// 缺省源：直接问一个**空 root**（config 的读取方对空 root 一律回退缺省值）。
	// 不 import selfupdate 拿它的 DefaultEndpoint 常量：selfupdate 依赖本包，会成环。
	defEp, defBr := config.ReleaseSource("")
	ep, br := config.ReleaseSource(root)
	return sources.AsSource(sources.Resolve(ep, br, defEp, defBr))
}

// fetchManifest 取依赖清单，返回清单与**提供它的源**。
//
// 只有一个源，所以这里没有任何回退/竞争：失败原因原样交给调用方去讲清楚。
func fetchManifest(ctx context.Context, root string, log *logbus.Bus) (*Manifest, sources.Source, error) {
	primary := releaseSource(root)
	m, err := FetchManifest(ctx, primary.Repo, primary.Branch)
	if err != nil {
		return nil, primary, err
	}
	sources.LogUsed(log, "依赖清单 "+ManifestRel, primary)
	return m, primary, nil
}

// Missing 返回本地尚未就位的包（按 Check 路径判断）。
func Missing(root string, m *Manifest) []Package {
	var out []Package
	for _, p := range m.Packages {
		if p.Check == "" {
			continue
		}
		if _, err := os.Stat(filepath.Join(root, filepath.FromSlash(p.Check))); err != nil {
			out = append(out, p)
		}
	}
	return out
}

// Inspect 只检查、不下载：返回清单里尚未就位的运行时包（清单拉不到时返回错误）。
//
// 用途（用户决策 2026-10-04）：启动时不再自动补齐运行环境 —— 以前一启动就会按清单把
// Go 工具链（70 MB）等下载下来，而"我这台机器后续不用 tools 了"的情况下那是白下载。
// 现在启动只调本函数如实报告缺什么，真正的下载交给「开发者」页的「补齐运行环境」按钮（Ensure）。
func Inspect(ctx context.Context, root string, log *logbus.Bus) ([]Package, error) {
	if root == "" {
		return nil, fmt.Errorf("未找到整合包目录")
	}
	m, _, err := fetchManifest(ctx, root, log)
	if err != nil {
		return nil, err
	}
	return Missing(root, m), nil
}

// Ensure 保证工具链就位：清单里缺什么补什么。返回是否真的装过东西。
//
// 全部已就位时不发任何网络请求之外的副作用（清单仍会拉一次，体积很小）；清单拉不到时
// 返回错误，由调用方决定是否降级（通常是退回"移出配置"的兼容路径）。
// progress 可为 nil，签名是 (包名, 已下载, 总大小)，用于界面上的进度条。
//
// 2026-10-05 业主口径「包就在盘上就该自动解压」：整合包自带 tools\manifest.json、且缺的包都能用
// 盘上的文件（整包或分片）满足 size+sha256 时，**连清单都不联网拉**（见 localRound）——
// 源不可达（甚至断网）也能把运行环境备齐。本地满足不了时安静地落到既有网络路径。
func Ensure(ctx context.Context, root string, log *logbus.Bus, progress func(name string, done, total int64)) (bool, error) {
	if root == "" {
		return false, fmt.Errorf("未找到整合包目录")
	}
	// localInstalled 记下"就地解压这一轮真的解压过东西"：万一本地解压之后仍不齐、要继续走网络那条路，
	// 返回值也不能把这一步抹掉（调用方据此决定要不要在界面上说"已获取 X MB"）。
	localInstalled := false
	if lm, err := LoadLocalManifest(root); err == nil {
		names := make([]string, 0, len(lm.Packages))
		for _, p := range lm.Packages {
			names = append(names, p.Name)
		}
		if _, _, queue, ok := localRound(root, names, false, log); ok {
			if len(queue) == 0 {
				okf(log, "运行环境已就地就位（零下载，无需解压）：%d 个包", len(names))
				return false, nil
			}
			logf(log, "整合包内自带 %s 与对应的包文件：就地解压（零下载，不访问发布源）", LocalManifestRel)
			installed, localErr := installQueueLocal(ctx, root, root, queue, log, progress)
			localInstalled = installed
			if localErr != nil {
				return installed, localErr
			}
			if len(Missing(root, lm)) == 0 {
				okf(log, "运行环境已就地解压齐备（零下载）：%d 个包", len(queue))
				return installed, nil
			}
			logf(log, "就地解压之后仍有包没就位，继续按发布仓库的依赖清单补齐…")
		}
	}
	m, src, err := fetchManifest(ctx, root, log)
	if err != nil {
		return localInstalled, err
	}
	missing := Missing(root, m)
	if len(missing) == 0 {
		return localInstalled, nil
	}
	installed, _, err := installOnSource(ctx, root, root, src, missing, log, progress)
	return installed || localInstalled, err
}

// ManifestProbeBudget 是**只读探测**拉一次依赖清单的总预算。
//
// 为什么要有这么个数：业主 2026-10-06 报「准备环境有些慢」，量下来慢的根本不是下载 ——
// 套件齐备时启动链上唯一可能发网络请求的就是这一次清单指纹探测（几 KB），而它三种结果
// 没有一个需要在遮罩里等（拿不到就写账本、下次连这次都省；看到新版也只报告不应用）。
// 这台机器实测同一请求直连 0.9–40 秒、走系统代理 1.5–40 秒，而 FetchManifest 用的客户端
// 总上限是 60 秒。12 秒是"多数情况能回、最坏也不拖"的折中；探测调用方仍可传更短的 ctx 覆盖它。
//
// 写成 var 是给单测留的接缝（用例把它改到几百毫秒来验证 ctx 真的生效，
// 否则这条用例会稳定占掉十几秒门禁时间）；运行期没有任何地方改它。
var ManifestProbeBudget = 12 * time.Second

// InspectManifest 只拉一次依赖清单，**不下载任何包**。
//
// 用途（2026-10-05 业主新要求"更新时自动检查替换旧资源旧依赖"）：受管资源校验要先用清单
// 指纹判断"发布方这轮有没有更新"。指纹没变就不必去取 24 MB 的包 —— 这是"零下载"那条验收的依据。
//
// 只有一个源，所以这里没有并发抢答（以前是两源 Race），整体上限压在 ManifestProbeBudget。
func InspectManifest(ctx context.Context, root string, log *logbus.Bus) (*Manifest, sources.Source, error) {
	if strings.TrimSpace(root) == "" {
		return nil, sources.Source{}, fmt.Errorf("未找到整合包目录")
	}
	ctx, cancel := context.WithTimeout(ctx, ManifestProbeBudget)
	defer cancel()

	return fetchManifest(ctx, root, log)
}

// ErrPackageNotInManifest 表示发布仓库的清单里根本没有调用方点名的那个包。
//
// 典型用途：启动器想拿"预编译的服务端程序"（server-bin）时，如果那份清单还是旧的（没有该包），
// 调用方据此给出可执行的报错"发布仓库的清单太旧，还没有 server-bin"。
// 没有备用源之后这个结论不再触发任何换源，只是让报错能点明"是清单缺包，不是网络坏了"。
//
// 值本身包着 sources.ErrPackageAbsent：errors.Is 对两者都成立，调用点可任选其一判断。
var ErrPackageNotInManifest = fmt.Errorf("%w（发布仓库的依赖清单里没有该包）", sources.ErrPackageAbsent)

// Outcome 报告一次"按清单补包"的结果。
type Outcome struct {
	// Installed 表示这次真的**下载或就地解压**过东西（2026-10-05 起包含"用整合包内随包的包文件
	// 就地解压"那一类：它同样写盘，调用方照样要据此报告"已获取"）。
	Installed bool
	// Source 是这次实际提供字节的来源（日志与界面据此说明"是谁给的"）；
	// 就地解压那一轮是 LocalSource（Repo = "(整合包内)"，绝不指向任何发布源）。
	Source sources.Source
	// AbsentNames 是"调用方点名、**发布仓库的清单里**没有"的包名。
	//
	// 为什么必须把它单独报出来（2026-10-05 实测）：EnsurePackages 对清单里没有的名字是
	// **静默忽略**的（见它的注释），于是"部分命中"会返回成功 —— 现场的已发布清单里有
	// server-configs、没有 server-bin，启动器把配置下回来、以为补过了，最后仍然缺服务端
	// 程序，报出来的却是"包本身不完整"这种查不下去的说法。有了它，报错能直接点明
	// "发布仓库的清单太旧，还没有 server-bin"。
	AbsentNames []string
}

// SelectPackages 从清单里挑出点名的包（纯函数，便于测试）。names 里任何一个都不在清单中时
// 返回 ErrPackageNotInManifest —— 这正是"这份清单太旧、还没有 server-bin"的判据。
func SelectPackages(m *Manifest, names []string) ([]Package, error) {
	if m == nil || len(names) == 0 {
		return nil, ErrPackageNotInManifest
	}
	want := make(map[string]bool, len(names))
	for _, n := range names {
		want[strings.TrimSpace(n)] = true
	}
	var out []Package
	for _, p := range m.Packages {
		if want[p.Name] {
			out = append(out, p)
		}
	}
	if len(out) == 0 {
		return nil, fmt.Errorf("%w：%s", ErrPackageNotInManifest, strings.Join(names, "、"))
	}
	return out, nil
}

// EnsurePackages 与 Ensure 相同，但**只处理点名的包**（清单里没有的名字会被忽略，并由返回值
// Outcome.AbsentNames 如实报出来；一个都没命中时返回 ErrPackageNotInManifest）。
//
// 为什么需要它（2026-10-05 目标"服务端程序走预编译产物，不再本机编译"）：裸启动器只缺
// 服务端程序时，只该下 `server-bin`（约 23 MB）。用 Ensure 的"缺什么补什么"会把 Go 工具链
// （67 MB）、依赖缓存（63 MB，2026-10-05 扩到模块图全覆盖后由 28 MB 涨上来）一并拖下来
// —— 与"不再需要 portable tools"的目标正相反。
func EnsurePackages(ctx context.Context, root string, names []string, log *logbus.Bus, progress func(name string, done, total int64)) (Outcome, error) {
	return ensureNamed(ctx, root, names, false, log, progress)
}

// EnsurePackagesForce 与 EnsurePackages 相同，但**忽略包自己的 Check 探测**，把点名的包无条件
// 重新下载并解压一遍。
//
// 为什么需要（2026-10-05 实测现场）：server-bin 的 Check 只是服务端程序
// （server/work/dfo-lan/bin/wireprobe-pvf.exe），包里同时还有 Go 会话编排 CLI
// （同目录的 dfolauncher.exe）。"程序在、CLI 缺失或被换成旧构建"是确实会出现的组合，而
// EnsurePackages 只看 Check，会认为这个包已经就位、直接跳过下载 —— 复核就会一直卡在
// "缺编排 CLI"上。此时强制重下一次（该包只有 3 个文件、约 23 MB）比让玩家自己比对缺了
// 哪个文件、去哪儿取，省事得多。
func EnsurePackagesForce(ctx context.Context, root string, names []string, log *logbus.Bus, progress func(name string, done, total int64)) (Outcome, error) {
	return ensureNamed(ctx, root, names, true, log, progress)
}

// RefreshPackagesTo 把点名的包**重新下载并解压到一个指定目录**（不是包根），并返回清单里
// 这几个包的元数据。调用方拿它当"发布版本真值"（逐文件 sha256 比对 / 替换过期文件）。
//
// 为什么单开一条（2026-10-05 业主新要求"更新时自动检查替换旧资源旧依赖"）：
//
//	"玩家盘上已存在但过期"的文件，用"缺什么补什么"永远换不掉 —— Check 命中了就跳过下载。
//	所以需要一个"拿到发布包里的权威字节"的入口，再由上层决定替换哪些文件、如何备份。
//	解压到临时目录（而不是直接覆盖包根）是刻意的：替换必须先备份、按文件判定与报告，
//	不能把整包无脑铺下去。
//
// destRoot 为空时按包根处理（等价于 EnsurePackagesForce，但返回包元数据）。
func RefreshPackagesTo(ctx context.Context, root, destRoot string, names []string, log *logbus.Bus, progress func(name string, done, total int64)) (Outcome, []Package, error) {
	if strings.TrimSpace(destRoot) == "" {
		destRoot = root
	}
	// force=true：跳过 Check，必须真的把包取回来（否则拿不到"发布版本真值"）。
	// localFirst=false：这条路要的正是**发布源上的权威字节与元数据**（调用方拿它当"发布版本
	// 真值"做逐文件比对）。若让它用整合包自带的那份清单，返回的元数据就变成"这份包自述的版本"，
	// "发布方这轮有没有更新"就永远看不出来 —— 那是这条路的全部意义所在。
	// 注意：单个包仍然会优先用盘上那份**与发布清单 size+sha256 一致**的文件（见 install），
	// 所以"本地有、且就是发布版本"时依然零下载，只是不再拿本地清单当权威。
	return ensureNamedTo(ctx, root, destRoot, names, true, false, log, progress)
}

// ensureNamed 是 EnsurePackages / EnsurePackagesForce 的公共实现；force 为真时跳过
// "缺什么补什么"的筛选，点名的一律重下。
func ensureNamed(ctx context.Context, root string, names []string, force bool, log *logbus.Bus, progress func(name string, done, total int64)) (Outcome, error) {
	out, _, err := ensureNamedTo(ctx, root, root, names, force, true, log, progress)
	return out, err
}

// ensureNamedTo 是 ensureNamed 的实现，多一个"解压到哪个根"（destRoot，空 = 包根 root）与
// "允不允许拿整合包自带的清单当权威"（localFirst），并把这次用到的包元数据（含 url/sha256/target）
// 一并返回 —— 上层要拿它当"发布版本真值"。
func ensureNamedTo(ctx context.Context, root, destRoot string, names []string, force, localFirst bool, log *logbus.Bus, progress func(name string, done, total int64)) (Outcome, []Package, error) {
	var out Outcome
	if root == "" {
		return out, nil, fmt.Errorf("未找到整合包目录")
	}
	if strings.TrimSpace(destRoot) == "" {
		destRoot = root
	}
	// ① 就地解压优先（业主 2026-10-05 口径：「这个在点击编译的时候检查到就应该自动解压」）：
	//    整合包自带 tools\manifest.json，且点名的、本地还缺的那些包都能用盘上的文件（整包或分片）
	//    满足 size+sha256 ⇒ 这一轮**一个网络请求都不发**。它也是"源不可达（甚至断网）也能把编译
	//    环境备齐"的依据：随包放的那份与源上那份是同一份字节（同一份清单的 size/sha256）。
	//    localFirst=false 时跳过（那条路要的是发布源的权威元数据，见 RefreshPackagesTo）。
	if localFirst {
		if _, sel, queue, ok := localRound(root, names, force, log); ok {
			if len(queue) == 0 {
				// 清单口径下全都已就位：零下载、零解压（与"check 命中就跳过"的既有语义一致）。
				out.Source = LocalSource
				return out, sel, nil
			}
			logf(log, "整合包内自带 %s 与对应的包文件：就地解压（零下载，不访问发布源）", LocalManifestRel)
			installed, err := installQueueLocal(ctx, root, destRoot, queue, log, progress)
			out.Installed, out.Source = installed, LocalSource
			return out, sel, err
		}
	}
	// ② 本地不够用（或整合包里没有清单）→ 网络路径：唯一源的清单 → 包。
	// 清单与它声明的包必然同源（只有一个源），不存在"清单来自 A、文件来自 B"的组合。
	m, src, err := fetchManifest(ctx, root, log)
	if err != nil {
		return out, nil, err
	}
	out.Source = src
	// selected 的挑选错误 = **点名的包一个都不在这份清单里**（源不对、或清单太旧到对不上）：
	// 这是唯一必须在这里收场的情况，报错如实点明是哪个源、缺哪些包。
	selected, selErr := SelectPackages(m, names)
	if selErr != nil {
		issue := sources.NewIssue(src, sources.Classify(selErr), selErr)
		return out, nil, fmt.Errorf("取不到发布仓库的预编译包：%s", issue.Describe())
	}
	// 部分命中（例如清单里有 server-configs、没有 server-bin）：照旧把能补的补上，并把缺席的
	// 包名如实报给调用方（Outcome.AbsentNames）—— 调用方据此给出"清单太旧"的可执行报错。
	//
	// 业主 2026-10-07 起没有备用源可换：以前这里会"改用备用源重取清单"再试一次，现在这条
	// 结论就是最终结论（不会再对着第二个源重取）。
	out.AbsentNames = absentNames(m, names)
	want := make(map[string]bool, len(selected))
	for _, p := range selected {
		want[p.Name] = true
	}
	queue := selected
	if !force {
		queue = nil
		for _, p := range Missing(root, m) {
			if want[p.Name] {
				queue = append(queue, p)
			}
		}
	}
	installed, used, err := installOnSource(ctx, root, destRoot, src, queue, log, progress)
	out.Installed, out.Source = installed, used
	return out, selected, err
}

// absentNames 返回"点名了、但这份清单里没有"的包名（保持调用方给出的顺序）。
//
// 为什么单独成函数：判"缺包"必须有**一个**判据。以前这里是用 SelectPackages 的返回值间接
// 推的（"有没有命中的包"），而 SelectPackages 在部分命中时**不报错**，于是"清单里有配置包、
// 没有服务端程序包"这种现场被静默当成成功（见 ensureNamed 的注释）。
func absentNames(m *Manifest, names []string) []string {
	want := make(map[string]bool, len(names))
	if m != nil {
		for _, p := range m.Packages {
			want[p.Name] = true
		}
	}
	var out []string
	for _, n := range names {
		n = strings.TrimSpace(n)
		if n == "" {
			continue
		}
		if !want[n] {
			out = append(out, n)
		}
	}
	return out
}

// install 把一个依赖包解压到 target 指定的目录（缺省 tools/）。
//
// 字节从哪来（2026-10-05 业主口径「这个在点击编译的时候检查到就应该自动解压」）：
//
//	① 整合包内**随包放好的那份文件**（按清单 url 命名，如 tools\tools-go.zip）如果与清单
//	   size+sha256 一致 → 直接拿它解压，**一个字节都不下载**；只有分片（tools-*.zip.partNN）时
//	   就地按名称顺序拼装（与网络分片同一份实现，见 shard.go 的 shardsInto）；
//	② 本地没有 / 校验不符 → 既有网络路径：先按清单 url 取整包（fetchPackage），取不到再退到
//	   <url>.partNN 分片；校验不符的本地文件**绝不被静默采用**，日志里给全期望与实际（见 local.go）。
//
// 解压那一段（进度、target、文件数复核、日志）两种来源共用 extractInto —— 不然"本地解压"与
// "下载解压"迟早会漂移（例如只有一侧复核了文件数）。
func install(ctx context.Context, root, destRoot, endpoint, branch string, p Package, log *logbus.Bus, progress func(name string, done, total int64)) error {
	if archive, cleanup, ok := localArchive(ctx, root, p, log); ok {
		// 只有"就地拼装出来的那份"才需要收尾删除；随包放的文件绝不能删（那是发布方的资产）。
		if cleanup != nil {
			defer cleanup()
		}
		return extractInto(destRoot, archive, p, log, progress)
	}

	dest := filepath.Join(root, "tools", p.Name+".zip")
	if p.Size > 0 {
		logf(log, "正在补下载 %s（%.1f MB）…", p.Name, float64(p.Size)/(1024*1024))
	} else {
		logf(log, "正在补下载 %s…", p.Name)
	}
	d := update.NewDownloader()
	url := selfupdate.RawURL(endpoint, branch, p.URL)
	// 进度与"整包/分片"的差别都在 fetchPackage 里消化（分片按整包口径累计，进度条不回跳）。
	if _, err := fetchPackage(ctx, d, url, dest, p, log, progress); err != nil {
		return fmt.Errorf("下载 %s 失败：%w", p.Name, err)
	}
	defer os.Remove(dest)
	return extractInto(destRoot, dest, p, log, progress)
}

// extractInto 把**已经校验过**的归档解压到目标目录，并复核文件数。
//
// 单独成函数是为了让"本地随包的那份"与"刚从网上下来的那份"走同一条解压路径：进度文案、
// target 目录（清单的 target）、文件数复核、落地日志都只有一份实现。
func extractInto(destRoot, archive string, p Package, log *logbus.Bus, progress func(name string, done, total int64)) error {
	// 解压阶段没有百分比：用 0/0 告诉界面"进入不确定阶段"，显示循环动画条而不是卡在 100%。
	if progress != nil {
		progress(p.Name, 0, 0)
	}
	// 解压目标由 manifest 的 target 决定（相对整合包根）：工具链进 tools/，
	// 服务端源码进 server/work/dfo-lan/。缺省仍是 tools/。
	n, err := extractZip(archive, targetDir(destRoot, p))
	if err != nil {
		return fmt.Errorf("解压 %s 失败：%w", p.Name, err)
	}
	if p.Files > 0 && n != p.Files {
		return fmt.Errorf("解压 %s 后文件数不符（期望 %d，实际 %d）", p.Name, p.Files, n)
	}
	logf(log, "%s 已就位（%d 个文件）%s", p.Name, n, note(p.Note))
	return nil
}

// installOnSource 在**同一个源**上把一组包装完。
//
// 只有一个源，所以这里没有任何"整轮换源重来"的逻辑（那套已随自动回退一起删除）：
// 任何一个包取不下来（HTTP 非 200 / 网络错误 / 超时 / sha256 校验失败）就**如实返回错误**，
// 由调用方讲清是哪个包、什么原因。
//
// 第二个返回值是**提供这些包的源**（就是 src，保留签名是为了调用方的日志/界面报告口径不变）。
func installOnSource(ctx context.Context, root, destRoot string, src sources.Source, queue []Package,
	log *logbus.Bus, progress func(name string, done, total int64)) (bool, sources.Source, error) {

	if len(queue) == 0 {
		return false, src, nil
	}
	if err := ctx.Err(); err != nil {
		return false, src, err
	}
	installed, err := installQueue(ctx, root, destRoot, src, queue, log, progress)
	if err != nil {
		issue := sources.NewIssue(src, sources.Classify(err), err)
		return installed, src, fmt.Errorf("取不到发布仓库的预编译包：%s", issue.Describe())
	}
	sources.LogUsed(log, "预编译包", src)
	return installed, src, nil
}

// installQueue 在**同一个源**上顺序装完队列里的包，返回是否真的装过东西。
func installQueue(ctx context.Context, root, destRoot string, src sources.Source, queue []Package,
	log *logbus.Bus, progress func(name string, done, total int64)) (bool, error) {

	installed := false
	for _, p := range queue {
		if err := install(ctx, root, destRoot, src.Repo, src.Branch, p, log, progress); err != nil {
			return installed, err
		}
		installed = true
	}
	return installed, nil
}

// extractZip 把 zip 解压到 destRoot，返回写出的文件数。
//
// 逐项校验目标路径必须落在 destRoot 之内，避免压缩包里的绝对路径或 .. 越界写文件。
func extractZip(zipPath, destRoot string) (int, error) {
	r, err := zip.OpenReader(zipPath)
	if err != nil {
		return 0, err
	}
	defer r.Close()
	base, err := filepath.Abs(destRoot)
	if err != nil {
		return 0, err
	}
	n := 0
	for _, f := range r.File {
		target, err := safeJoin(base, f.Name)
		if err != nil {
			return n, err
		}
		if f.FileInfo().IsDir() {
			if err := os.MkdirAll(target, 0o755); err != nil {
				return n, err
			}
			continue
		}
		if err := os.MkdirAll(filepath.Dir(target), 0o755); err != nil {
			return n, err
		}
		if err := writeFileFromZip(f, target); err != nil {
			return n, err
		}
		n++
	}
	return n, nil
}

// targetDir 返回某个包的解压根目录（相对整合包根）；manifest 未写 target 时按 tools/ 处理。
func targetDir(root string, p Package) string {
	target := strings.TrimSpace(p.Target)
	if target == "" {
		target = "tools"
	}
	return filepath.Join(root, filepath.FromSlash(target))
}

// safeJoin 把压缩包内的相对路径拼到 base 下，并拒绝任何越界路径。
func safeJoin(base, name string) (string, error) {
	rel := filepath.FromSlash(strings.TrimLeft(name, "/"))
	target := filepath.Join(base, rel)
	clean := filepath.Clean(target)
	if clean != base && !strings.HasPrefix(clean, base+string(os.PathSeparator)) {
		return "", fmt.Errorf("压缩包内路径越界：%s", name)
	}
	return clean, nil
}

func writeFileFromZip(f *zip.File, target string) error {
	rc, err := f.Open()
	if err != nil {
		return err
	}
	defer rc.Close()
	out, err := os.OpenFile(target, os.O_CREATE|os.O_WRONLY|os.O_TRUNC, 0o644)
	if err != nil {
		return err
	}
	if _, err := io.Copy(out, rc); err != nil {
		_ = out.Close()
		return err
	}
	return out.Close()
}

func logf(log *logbus.Bus, format string, args ...any) {
	if log != nil {
		log.Info(format, args...)
	}
}

// warnf 是"这件事不对劲、但流程还能继续"的日志（本地包校验不符、本地分片不能拼装…）。
//
// 与 logf 分开是刻意的：本地文件与清单不符必须一眼看见（它是"为什么又去联网了"的答案），
// 混在普通信息流里会被忽略。
func warnf(log *logbus.Bus, format string, args ...any) {
	if log != nil {
		log.Warn(format, args...)
	}
}

// okf 是"这一步真的做成了"的日志（就地解压齐备等）。
func okf(log *logbus.Bus, format string, args ...any) {
	if log != nil {
		log.OK(format, args...)
	}
}

func note(s string) string {
	if strings.TrimSpace(s) == "" {
		return ""
	}
	return "（" + s + "）"
}
