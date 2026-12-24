// Package update 实现"跟随上游仓库提交"的服务端更新（用户决策 v1.3）。
//
// 机制（零上游负担）：上游正常 push 即可，无需发布清单、无需打 zip——
//
//	检查：GET /repository/commits?ref_name=<branch>&per_page=1   （秒级）
//	增量：GET /repository/compare?from=<基线>&to=<远端>          （变更文件列表）
//	下载：GET /repository/files/<path>/raw?ref=<SHA>             （只取变化的文件）
//
// 上面的 URL 是 GitLab 系（gitgud.io 等）API v4 的形态；更新源指向 GitHub 时自动切到
// GitHub REST API v3（apiBase 按主机判断方言，见 API 类型与各 URL 构造方法），语义等价。
//
// 硬约束：只应用 `server/` 子树内的变更，其余（client/、tools/、根目录文件等）一律忽略。
// 安全：应用前逐文件备份；任一步失败自动回滚；基线（已同步的上游 SHA）单独记录。
package update

import (
	"context"
	"encoding/json"
	"encoding/xml"
	"errors"
	"fmt"
	"io"
	"net/http"
	"net/url"
	"os"
	"path"
	"path/filepath"
	"sort"
	"strconv"
	"strings"
	"sync"
	"time"

	"dfolauncher/internal/config"
	"dfolauncher/internal/logbus"
	"dfolauncher/internal/nethealth"
	"dfolauncher/internal/sources"
)

// 默认跟随目标（用户决策：默认跟随 main，设置中可关闭或改分支/标签）。
// 业主 2026-10-07 定稿：服务端源码/发布仓库侧**只有一个源** ——
// https://gitgud.io/fuckworld/115 @ main。以前缺省指 GitHub 镜像（KinkOwO/115，更早是
// suiyuxuan64-ship-it/115），那两个地址已按"其它源删除"的要求列为历史源，由
// internal/config.MigrateLegacySources 在启动时改写成当前主源。
// 这里与 config.defaultUpdateEndpoint 必须一致（两处改动要同步）。
const (
	DefaultEndpoint = "https://gitgud.io/fuckworld/115"
	DefaultBranch   = "main"

	// CompareDiffLimit 是 GitLab compare 接口 diffs 数组的实测上限，超出部分被静默截断
	// （2026-09-21 玩家实测：130 个文件的变更只返回前 100 条）。清单里的文本类文件已改由
	// tree 比对兜底（不受此限制），达到该值仍会在日志里提醒"清单可能不完整"。
	CompareDiffLimit = 100
)

// Options 是跟随更新的运行参数。
type Options struct {
	Endpoint string
	Branch   string
	Root     string      // 项目根（应用更新时使用）
	Log      *logbus.Bus // 可为 nil
	Progress func(stage string, done, total int64)

	// TargetRef 覆盖"这次要同步到的目标 ref"（用户 2026-10-04 的"本地回退"）：
	// 默认（空）按 Branch 取该分支最新提交；填某个提交 SHA / 标签名时，Check 就以它为远端目标。
	//
	// 目标**可以比基准更旧** —— 语义天然变成"回退"：目标里不存在的文件走 compare 的删除动作，
	// 内容有差异的按目标覆盖（tree 内容比对负责），目标里新增的文件同样会下载。
	// 注意它只影响"这一次同步到哪"，不改变跟随目标（Options.Branch / 设置里的 update.branch）：
	// 回退之后基线落到目标提交上，下次"检查更新"照旧对比跟随分支的最新，于是还能往前走。
	TargetRef string

	// Force 表示"强制对齐上游"：跳过本地改动保护（localguard.go），本地改过的文件也照旧被
	// 覆盖/删除。默认 false = 本地改动保留（业主 2026-10-06 口径）。应急开关也可以用环境变量
	// DFO_UPDATE_FORCE=1（见 forceLocalOverwrite），界面上暂时没有这个开关。
	Force bool

	// client 是单测注入的 HTTP 客户端（为零值时各阶段按自己的超时新建，见 httpClient）。
	// 存在的理由：暂存/落地那几种失败类（DNS 不解析、TLS 断流、玩家取消）必须在**不碰真网络**
	// 的前提下钉住"活树一个字节都不动、进度全部保留"。
	client *http.Client
}

// httpClient 返回该阶段使用的 HTTP 客户端：测试注入优先，否则按阶段超时新建。
func (o Options) httpClient(timeout time.Duration) *http.Client {
	if o.client != nil {
		return o.client
	}
	return nethealth.Client(timeout)
}

func (o Options) endpoint() string {
	if strings.TrimSpace(o.Endpoint) == "" {
		return DefaultEndpoint
	}
	return strings.TrimRight(strings.TrimSpace(o.Endpoint), "/")
}

func (o Options) branch() string {
	if strings.TrimSpace(o.Branch) == "" {
		return DefaultBranch
	}
	return strings.TrimSpace(o.Branch)
}

// API 描述一个更新源的 API 基地址与协议方言。
//
//	GitLab 系（gitgud.io 等）：https://host/api/v4/projects/<用户>%2F<仓库>
//	GitHub：                  https://api.github.com/repos/<用户>/<仓库>
type API struct {
	Base   string
	GitHub bool
	// RawBase 是网页风格 raw 直链前缀：GitHub 为 https://raw.githubusercontent.com/<用户>/<仓库>，
	// 免登录可用，按 {ref}/{path} 拼接下载单个文件。
	RawBase string
}

// apiBase 把仓库网页地址转换成对应的 API 基地址（按主机自动选方言）：
//
//	https://gitgud.io/fuckworld/115 → https://gitgud.io/api/v4/projects/fuckworld%2F115
//	https://github.com/user/115     → https://api.github.com/repos/user/115
func apiBase(endpoint string) (API, error) {
	u, err := url.Parse(endpoint)
	if err != nil {
		return API{}, fmt.Errorf("更新源地址无效：%w", err)
	}
	if u.Host == "" {
		return API{}, fmt.Errorf("更新源地址无效：%s", endpoint)
	}
	proj := strings.Trim(u.Path, "/")
	if proj == "" {
		return API{}, fmt.Errorf("更新源地址应形如 https://gitgud.io/<用户>/<仓库>")
	}
	if u.Host == "gitee.com" {
		return API{}, fmt.Errorf("Gitee 更新源已移除（v1.4.12），请在设置页改用 GitHub 镜像或 GitLab 官方源")
	}
	if u.Host == "github.com" {
		parts := strings.Split(proj, "/")
		if len(parts) != 2 || parts[0] == "" || parts[1] == "" {
			return API{}, fmt.Errorf("GitHub 更新源地址应形如 https://github.com/<用户>/<仓库>")
		}
		return API{
			Base:    fmt.Sprintf("https://api.github.com/repos/%s/%s", url.PathEscape(parts[0]), url.PathEscape(parts[1])),
			GitHub:  true,
			RawBase: fmt.Sprintf("https://raw.githubusercontent.com/%s/%s", url.PathEscape(parts[0]), url.PathEscape(parts[1])),
		}, nil
	}
	return API{Base: fmt.Sprintf("%s://%s/api/v4/projects/%s", u.Scheme, u.Host, url.PathEscape(proj))}, nil
}

// APIBase 导出 apiBase，供"上游文件清单对账"这类功能复用（例如找出本地残留的源文件）。
func APIBase(endpoint string) (API, error) {
	return apiBase(endpoint)
}

// commitsURL 返回"分支最新提交"接口的 URL。
func (a API) commitsURL(branch string) string {
	if a.GitHub {
		return fmt.Sprintf("%s/commits?sha=%s&per_page=1", a.Base, url.QueryEscape(branch))
	}
	return fmt.Sprintf("%s/repository/commits?per_page=1&ref_name=%s", a.Base, url.QueryEscape(branch))
}

// compareURL 返回 from..to 变更对比接口的 URL。
//
// straight=true 切换成**两点**比较（GitLab 的 straight、GitHub 的 two_dot），两个方向都报完整差异；
// 默认的三点比较（`from...to`，只看 to 相对 merge base 的变化）在**反向**请求上是空的：
// from=较新的基线、to=较旧的目标时，to 本身就是 merge base ⇒ 真实响应 commits 0 / diffs 0。
// 2026-10-12 实测 gitgud.io/fuckworld/115（from=2bec94ba&to=e487a5fd ⇒ 0 条；同一对带 straight=true
// ⇒ 24 条，其中 14 条 deleted_file），而"回退/切换到旧提交"打的正是这个反向请求 ——
// 删除动作与 UpstreamTouched 都只来自 compare，所以那条路上必须由 checkOne 补一次两点比较。
// 正向（基线是目标祖先）时两点与三点等价，所以**不要**无条件带这个参数：上游改写历史（force-push/rebase）
// 时两点比较会多报出删除动作，那是要拿玩家本地源码去删的判据，风险方向相反。
func (a API) compareURL(from, to string, straight bool) string {
	if a.GitHub {
		u := fmt.Sprintf("%s/compare/%s...%s", a.Base, url.PathEscape(from), url.PathEscape(to))
		if straight {
			return u + "?two_dot=true"
		}
		return u
	}
	u := fmt.Sprintf("%s/repository/compare?from=%s&to=%s", a.Base, url.QueryEscape(from), url.QueryEscape(to))
	if straight {
		return u + "&straight=true"
	}
	return u
}

// rawURL 返回按 ref（提交/分支）下载单个文件内容的 URL。
//
// GitLab 用 API raw（/repository/files/<path>/raw?ref=…）；GitHub 用网页风格 raw 直链
// （{RawBase}/{ref}/{path}），免登录可用。
func (a API) rawURL(p, ref string) string {
	if a.GitHub {
		return fmt.Sprintf("%s/%s/%s", a.RawBase, url.PathEscape(ref), p)
	}
	return fmt.Sprintf("%s/repository/files/%s/raw?ref=%s", a.Base, url.PathEscape(p), url.QueryEscape(ref))
}

// treeURL 返回上游文件清单的 URL（GitLab 按 scope 分页；GitHub 一次拉全树、scope 本地过滤）。
func (a API) treeURL(branch, scope string, page int) string {
	if a.GitHub {
		return fmt.Sprintf("%s/git/trees/%s?recursive=1", a.Base, url.PathEscape(branch))
	}
	return fmt.Sprintf("%s/repository/tree?path=%s&recursive=true&per_page=100&page=%d&ref=%s",
		a.Base, url.QueryEscape(scope), page, url.QueryEscape(branch))
}

// Commit 是一条远端提交的摘要（用于展示）。
type Commit struct {
	SHA      string `json:"sha"`
	ShortSHA string `json:"short_sha"`
	Title    string `json:"title"`
	Author   string `json:"author"`
	When     string `json:"when"`
}

// FileAction 表示一个文件变更的类型。
type FileAction string

// 变更类型。
const (
	ActionAdd    FileAction = "add"
	ActionUpdate FileAction = "update"
	ActionDelete FileAction = "delete"
)

// FileChange 是 server/ 子树内的一个待应用变更。
type FileChange struct {
	Path   string     `json:"path"`
	Action FileAction `json:"action"`
}

// CheckResult 是一次"检查上游更新"的结果。
type CheckResult struct {
	Endpoint   string       `json:"endpoint"`
	Branch     string       `json:"branch"`
	Baseline   string       `json:"baseline"`
	Remote     Commit       `json:"remote"`
	HasUpdate  bool         `json:"has_update"`
	NoBaseline bool         `json:"no_baseline"`
	Commits    []Commit     `json:"commits"`
	Files      []FileChange `json:"files"`
	Ignored    int          `json:"ignored"` // server/ 之外的变化数量（会被忽略）

	// DiffsTruncated 表示 compare 接口返回的 diffs 达到了它的数量上限（实测 100 条），
	// 变更清单可能不完整。判据取的是**接口原始条数**（过滤 server/ 之前），因为被丢掉的
	// 正是那些排在上限之外的条目。文本类文件已由 tree 比对兜底（DiffTextFiles），删除动作
	// 与二进制新增仍依赖 compare —— 应用完成后另有全量对账（ReconcileTree）兜底。
	//
	// 它是**接口那一份**的原始事实，不因为补齐而撤销：有没有真的补上看 DiffsHealed。
	DiffsTruncated bool `json:"diffs_truncated"`

	// DiffsHealed 表示 DiffsTruncated 虽然为真，但"上游本次动过哪些文件"已经改由
	// upstreamChangesFromTrees 用两份**完整**的上游清单（基线 / 目标）自己比出来了：
	// 于是 UpstreamTouched 与删除动作都不再受那 100 条上限的摆布。
	//
	// 为什么单独一条而不写回 DiffsTruncated：截断发生在接口那一层是发生过的事实，
	// 而"这次有没有漏判"是另一件事。false 的两种情形要靠 DiffsTruncated 区分 ——
	// "没截断"与"截断了但补不了（取不到完整清单）"后果完全不同，前者照常用 compare 结果，
	// 后者必须让玩家知道"这次看到的清单可能少几条"。
	DiffsHealed bool `json:"diffs_healed"`

	// TreeDegraded 表示本次**没能**拿到上游文本清单（GitHub 的 git/trees 返回 truncated，
	// 见 ErrTreeTruncated），因此"哪些文本类文件不一致"这次查不出来，清单退回 compare 的
	// diffs。与 DiffsTruncated 的区别：那个是"清单可能少了几条"，这个是"文本类完全没比"。
	TreeDegraded bool `json:"tree_degraded"`

	// TargetRef 是本次实际取的目标 ref（回退时是所选提交 SHA/标签名，否则等于 Branch）。
	// Remote 则是该 ref 解析出来的提交。
	TargetRef string `json:"target_ref"`

	// UpstreamTouched 是**上游本次提交真的改动过**的 server/ 文件路径集合
	// （取自 compare 的 diffs：基线 → 目标）。
	//
	// 它必须单独带出来，不能靠 Files 里那一条 FileChange 的 Action 反推 —— 那份清单是
	// "上游 tree vs 本地内容" 的**全量**对账结果：一个文件只要上游与本地内容不同就会进清单，
	// 这个差异既可能来自"上游改了、本地没跟上"，也可能来自"本地改过"。两者在清单里长得
	// 一模一样，**无法区分**。
	//
	// 于是"两边都改"的判定（见 localguard.go 的 isUpstreamConflict）只能用这里这一份：
	// 只有上游在自己那次提交里真的动过的文件，才谈得上与本地改动冲突。基线 == 目标时
	// （最常见的形态：本地已在最新提交上、0 个新提交）这个集合为空 —— 那时清单里的每一条
	// 差异都只是本地改动，必须保留，否则就是把玩家自己的成果拿上游覆盖掉。
	//
	// 不导出到 JSON：这是内部判据，界面只需要 Files。
	UpstreamTouched map[string]bool `json:"-"`
}

// retiredCatalogExports 是已由 PVF 直读替代的旧导出，更新对账不得重新下载。
var retiredCatalogExports = map[string]bool{
	"amplify-grimoire.json":                       true,
	"amplify-tickets.json":                        true,
	"amplify-upgrade.json":                        true,
	"apocalypse.generated.json":                   true,
	"attunement-candidates.json":                  true,
	"attunement-rewards.generated.json":           true,
	"black-purgatory-rewards.json":                true,
	"bleeding-mine-rewards.json":                  true,
	"booster-catalog.json":                        true,
	"boxes.json":                                  true,
	"clear-cube-source.json":                      true,
	"dungeons.full.json":                          true,
	"dungeons.generated.json":                     true,
	"dungeons.hell-party-maps.json":               true,
	"dungeons.layer-revisits.json":                true,
	"dungeons.maze-chance-rates.json":             true,
	"dungeons.next28.json":                        true,
	"dungeons.odyssey-candidate.json":             true,
	"dungeons.odyssey-merged-candidate.json":      true,
	"dungeons.odyssey-release.json":               true,
	"dungeons.odyssey-scenes-candidate.json":      true,
	"dungeons.odyssey-scenes-release.json":        true,
	"dungeons.skycastle-candidate.json":           true,
	"dungeons.skycastle-release.json":             true,
	"dungeons.terminal-scenes.json":               true,
	"dungeons.tournament-quest-maps.json":         true,
	"dungeons.tower-of-dazzlement-maps.json":      true,
	"dungeons.tower-of-grief-maps.json":           true,
	"dungeons.training-room.json":                 true,
	"enchant-beads.json":                          true,
	"equipment-create-cost.generated.json":        true,
	"equipment-full.data":                         true,
	"equipment-full.index.json":                   true,
	"equipment-journal.generated.json":            true,
	"equipment-knight-shield.full-candidate.json": true,
	"equipment.current35.json":                    true,
	"equipment.current37.json":                    true,
	"item-materials.json":                         true,
	"item-period-tags.json":                       true,
	"items.index.json":                            true,
	"itemshop-candidate.json":                     true,
	"lottery-equipment-pools.json":                true,
	"lottery-item-7772.json":                      true,
	"lottery-item-pools.json":                     true,
	"oath-grades.json":                            true,
	"odyssey-chapter-drop-candidate.json":         true,
	"odyssey-chapter-drop-release.json":           true,
	"odyssey-chapters-candidate.json":             true,
	"odyssey-chapters-release.json":               true,
	"odyssey-currency.json":                       true,
	"odyssey-growth-candidate.json":               true,
	"odyssey-growth-release.json":                 true,
	"odyssey-rewards-release.json":                true,
	"odyssey-weapon-box-candidate.json":           true,
	"odyssey-weapon-box-release.json":             true,
	"progression.next25.json":                     true,
	"quest-equipment.current37.json":              true,
	"quest-equipment.next29.json":                 true,
	"quests.generated.json":                       true,
	"randomoption.current37.json":                 true,
	"reinforcement-gold.json":                     true,
	"reinforcement-tickets.json":                  true,
	"selection-boxes-candidate.json":              true,
	"shop-cera-release.json":                      true,
	"shop-next-candidate.json":                    true,
	"shop-prices.json":                            true,
	"shop-purchase-pilot.json":                    true,
	"shop-special-candidate.json":                 true,
	"shop-vault-release.json":                     true,
	"skills.awakening-candidate.json":             true,
	"skills.next27.json":                          true,
	"skills.release.json":                         true,
	"skin-storage-items.json":                     true,
	"stackable-periods.json":                      true,
	"town.generated.json":                         true,
	"tutorial-dungeons.current36.json":            true,
	"tutorial-routes.current35.json":              true,
	"vault.generated.json":                        true,
	"world.generated.json":                        true,
}

// isServerPath 判断路径是否属于现用服务端的更新范围。
func isServerPath(p string) bool {
	if p != "server" && !strings.HasPrefix(p, "server/") {
		return false
	}
	if p == "server/work/dfo-lan/cmd/gmtool" || strings.HasPrefix(p, "server/work/dfo-lan/cmd/gmtool/") {
		return false
	}
	const catalogs = "server/work/dfo-lan/configs/"
	return !strings.HasPrefix(p, catalogs) || !retiredCatalogExports[strings.TrimPrefix(p, catalogs)]
}

// latestCommit 读取分支上的最新提交。
//
// GitHub 走**提交 Atom 订阅**（.../commits/<branch>.atom）而不是 api.github.com：
// 未登录的 GitHub API 配额是 60 次/小时/**每 IP**（超限返回 403，且响应体里什么都不解释），
// 而 atom 订阅不计入这份配额 —— 现场（2026-10-05 18:51）就是这个 403 把「以此为起点」
// 顶掉的。GitLab 没有对应的旁路，仍走 v4 API。
func latestCommit(ctx context.Context, client *http.Client, a API, branch string) (Commit, error) {
	if a.GitHub {
		if c, err := latestCommitAtom(ctx, client, a, branch); err == nil {
			return c, nil
		} else if !errors.Is(err, errAtomUnavailable) {
			// atom 拉到了但解析不出来（上游改格式）：如实报出去，不要悄悄退回 API 继续烧配额。
			return Commit{}, err
		}
		// errAtomUnavailable（404/403/网络）：退回 API，行为与以前一致。
	}
	return latestCommitAPI(ctx, client, a, branch)
}

// errAtomUnavailable 表示"这个源上没有 atom 订阅（或不支持该方法）"，调用方应退回 API。
var errAtomUnavailable = errors.New("atom 订阅不可用")

// atomURL 返回提交 Atom 订阅地址（GitHub：https://github.com/<用户>/<仓库>/commits/<分支>.atom）。
func (a API) atomURL(branch string) string {
	if !strings.HasSuffix(a.RawBase, "/") {
		// RawBase 形如 https://raw.githubusercontent.com/<用户>/<仓库>：把主机换成网页站即可。
		if u, err := url.Parse(a.RawBase); err == nil && u.Host == "raw.githubusercontent.com" {
			return fmt.Sprintf("https://github.com%s/commits/%s.atom", u.Path, url.PathEscape(branch))
		}
	}
	return ""
}

// commitAtom 是"取哪个 atom 地址"的注入点（单测用它指向替身服务器，避免真打 GitHub）。
var commitAtom = func(a API, branch string) string { return a.atomURL(branch) }

// latestCommitAtom 读 GitHub 的提交 Atom 订阅。
//
// 只要**两条**信息：最新提交的完整 SHA 与标题/作者/时间（与 API 的 commits?per_page=1 同构）。
// 非 200（404：订阅关闭或分支不存在；403：被墙/被限）时返回 errAtomUnavailable，由调用方退回 API。
func latestCommitAtom(ctx context.Context, client *http.Client, a API, branch string) (Commit, error) {
	u := commitAtom(a, branch)
	if u == "" {
		return Commit{}, errAtomUnavailable
	}
	req, err := http.NewRequestWithContext(ctx, http.MethodGet, u, nil)
	if err != nil {
		return Commit{}, errAtomUnavailable
	}
	req.Header.Set("Accept", "application/atom+xml, application/xml;q=0.9, */*;q=0.8")
	// 与 fetchJSON 同一个在途闸门：提交订阅也在 github.com 上，别让它成为绕过并发上限的后门。
	release, err := apiAcquire(ctx, u)
	if err != nil {
		return Commit{}, errAtomUnavailable
	}
	defer release()
	resp, err := client.Do(req)
	if err != nil {
		// 与 fetchJSON / downloadOnce 同一条兜底：直连不通（国内网络常见）时用 Windows 系统
		// 代理重试一次。少了这一步，atom 会在"直连被墙、系统代理可用"的机器上白失败、
		// 然后退回 API —— 又把玩家推回 403 那条路（现场就是这个组合）。
		if proxyResp, proxyErr := proxyFallbackDo(ctx, req, client.Timeout); proxyErr == nil {
			resp = proxyResp
		} else {
			return Commit{}, errAtomUnavailable
		}
	}
	defer resp.Body.Close()
	if resp.StatusCode != http.StatusOK {
		return Commit{}, errAtomUnavailable
	}
	data, err := io.ReadAll(io.LimitReader(resp.Body, 1<<20))
	if err != nil {
		return Commit{}, errAtomUnavailable
	}
	return parseCommitAtom(data, branch)
}

// parseCommitAtom 解析 GitHub 提交订阅的正文（与网络分离，便于单测钉住格式变化）。
func parseCommitAtom(data []byte, branch string) (Commit, error) {
	var feed struct {
		Entries []struct {
			ID      string `xml:"id"`
			Title   string `xml:"title"`
			Updated string `xml:"updated"`
			Author  struct {
				Name string `xml:"name"`
			} `xml:"author"`
		} `xml:"entry"`
	}
	if err := xml.Unmarshal(data, &feed); err != nil {
		return Commit{}, fmt.Errorf("解析上游提交订阅失败：%w", err)
	}
	if len(feed.Entries) == 0 {
		return Commit{}, fmt.Errorf("分支 %s 的提交订阅里没有任何提交（或分支不存在）", branch)
	}
	e := feed.Entries[0]
	// id 形如 tag:github.com,2008:Grit::Commit/<完整 sha>
	sha := e.ID
	if i := strings.LastIndex(sha, "/"); i >= 0 {
		sha = sha[i+1:]
	}
	if len(sha) < 7 {
		return Commit{}, fmt.Errorf("提交订阅里的 id 认不出 SHA：%q", e.ID)
	}
	short := sha
	if len(short) > 8 {
		short = short[:8]
	}
	return Commit{
		SHA: sha, ShortSHA: short, Title: strings.TrimSpace(e.Title),
		Author: strings.TrimSpace(e.Author.Name), When: friendlyTime(e.Updated),
	}, nil
}

// latestCommitAPI 是原来的实现：走源站的 API（GitLab v4 / GitHub api.github.com）。
func latestCommitAPI(ctx context.Context, client *http.Client, a API, branch string) (Commit, error) {
	u := a.commitsURL(branch)
	var raw []struct {
		ID         string `json:"id"` // GitLab
		ShortID    string `json:"short_id"`
		Title      string `json:"title"`
		AuthorName string `json:"author_name"`
		CreatedAt  string `json:"created_at"`
		SHA        string `json:"sha"` // GitHub
		Commit     struct {
			Message string `json:"message"`
			Author  struct {
				Name string `json:"name"`
				Date string `json:"date"`
			} `json:"author"`
		} `json:"commit"`
	}
	if err := fetchJSON(ctx, client, u, &raw); err != nil {
		return Commit{}, fmt.Errorf("读取上游提交失败：%w", err)
	}
	if len(raw) == 0 {
		return Commit{}, fmt.Errorf("分支 %s 上没有任何提交（或分支不存在）", branch)
	}
	c := raw[0]
	if a.GitHub {
		short := c.SHA
		if len(short) > 8 {
			short = short[:8]
		}
		return Commit{
			SHA: c.SHA, ShortSHA: short, Title: c.Commit.Message,
			Author: c.Commit.Author.Name, When: friendlyTime(c.Commit.Author.Date),
		}, nil
	}
	return Commit{
		SHA: c.ID, ShortSHA: c.ShortID, Title: c.Title,
		Author: c.AuthorName, When: friendlyTime(c.CreatedAt),
	}, nil
}

// compare 计算 from..to 之间的提交与变更文件（只保留 server/ 子树）。
//
// GitLab 用 diffs[]（new_file/deleted_file/renamed_file 布尔位），GitHub 用 files[]
// （filename/status 字符串：added/modified/deleted/renamed），两份响应都塞进同一个
// struct 里按方言解析。GitHub 的 renamed 不带旧路径，只能"新路径写入"（旧路径残留的风险
// 很低：该仓库基本不重命名 server/ 文件；若真发生，文本类会被 tree 对账重新发现）。
//
// straight 选两点/三点比较，语义与代价写在 compareURL 的注释里（反向请求只有两点比较才有内容）。
//
// 第四个返回值 truncated 表示接口返回的 diffs 达到了 CompareDiffLimit（**过滤前**的原始
// 条数），即清单可能不完整 —— 由调用方写进 CheckResult 并在日志里提示。
func compare(ctx context.Context, client *http.Client, a API, from, to string,
	straight bool) ([]Commit, []FileChange, int, bool, error) {
	u := a.compareURL(from, to, straight)
	type item struct {
		ID         string `json:"id"` // GitLab
		ShortID    string `json:"short_id"`
		Title      string `json:"title"`
		AuthorName string `json:"author_name"`
		CreatedAt  string `json:"created_at"`
		SHA        string `json:"sha"` // GitHub
		Commit     struct {
			Message string `json:"message"`
			Author  struct {
				Name string `json:"name"`
				Date string `json:"date"`
			} `json:"author"`
		} `json:"commit"`
	}
	type diff struct {
		NewPath     string `json:"new_path"` // GitLab
		OldPath     string `json:"old_path"`
		NewFile     bool   `json:"new_file"`
		DeletedFile bool   `json:"deleted_file"`
		RenamedFile bool   `json:"renamed_file"`
		Filename    string `json:"filename"` // GitHub
		Status      string `json:"status"`
	}
	var cmp struct {
		Commits []item `json:"commits"`
		Diffs   []diff `json:"diffs"`
		Files   []diff `json:"files"` // GitHub 用 files
	}
	if err := fetchJSON(ctx, client, u, &cmp); err != nil {
		return nil, nil, 0, false, fmt.Errorf("计算变更失败：%w", err)
	}

	commits := make([]Commit, 0, len(cmp.Commits))
	for _, c := range cmp.Commits {
		if a.GitHub {
			short := c.SHA
			if len(short) > 8 {
				short = short[:8]
			}
			commits = append(commits, Commit{
				SHA: c.SHA, ShortSHA: short, Title: c.Commit.Message,
				Author: c.Commit.Author.Name, When: friendlyTime(c.Commit.Author.Date),
			})
			continue
		}
		commits = append(commits, Commit{
			SHA: c.ID, ShortSHA: c.ShortID, Title: c.Title,
			Author: c.AuthorName, When: friendlyTime(c.CreatedAt),
		})
	}

	var files []FileChange
	idx := map[string]int{}
	ignored := 0
	add := func(p string, action FileAction) {
		p = path.Clean(filepath.ToSlash(p))
		if p == "." || p == "" {
			return
		}
		if !isServerPath(p) {
			ignored++
			return
		}
		// 本地维护的运行时文件与本地专有目录（bin/ runtime/）必须和 tree 路径用同一道闸门：
		// 这里曾经只查 isServerPath，于是上游在区间内删除/改动这些路径时，compare 的 diff
		// 会长驱直入 —— Apply 阶段真的把玩家本地维护的文件删掉或覆盖掉
		//（审计用"本地维护的存档配置"的 deleted_file 复现）。upstream.go 的注释明确承诺
		// 这些路径"永不参与 tree 清单与对账、任何情况下都不能拿上游的东西覆盖它们"。
		if localOnlyDir(p) || localMaintained[p] {
			ignored++
			return
		}
		if i, ok := idx[p]; ok {
			files[i].Action = action // 同一文件多次变化：以最后一个动作为准
			return
		}
		idx[p] = len(files)
		files = append(files, FileChange{Path: p, Action: action})
	}
	diffs := cmp.Diffs
	if a.GitHub {
		diffs = cmp.Files
	}
	// 上限判据用**接口原始条数**：compare 截断丢掉的正是排在上限之外的条目，
	// 拿过滤 server/ 之后的条数去比会漏报（玩家实际受害的正是被丢掉的那部分）。
	diffsTruncated := len(diffs) >= CompareDiffLimit
	for _, d := range diffs {
		if a.GitHub {
			switch d.Status {
			case "deleted", "removed": // GitHub 用 removed
				add(d.Filename, ActionDelete)
			case "added":
				add(d.Filename, ActionAdd)
			case "renamed":
				add(d.Filename, ActionUpdate) // GitHub 不提供旧路径，见函数注释
			default:
				add(d.Filename, ActionUpdate)
			}
			continue
		}
		switch {
		case d.DeletedFile:
			add(d.NewPath, ActionDelete)
		case d.RenamedFile:
			add(d.OldPath, ActionDelete) // 旧路径删除
			add(d.NewPath, ActionUpdate) // 新路径写入
		case d.NewFile:
			add(d.NewPath, ActionAdd)
		default:
			add(d.NewPath, ActionUpdate)
		}
	}
	sort.Slice(files, func(i, j int) bool { return files[i].Path < files[j].Path })
	return commits, files, ignored, diffsTruncated, nil
}

// upstreamChangesFromTrees 用**两份完整的**上游清单（基线提交、目标提交）自己比出
// "上游本次真的动过的 server/ 文件"：新增 / 改写 / 删除。
//
// 它存在的理由是 compare 的那 100 条上限（CompareDiffLimit）：diffs 超出部分被**静默**丢弃，
// 而有两样东西只有 compare 这一个来源 ——
//   - UpstreamTouched（本地改动保护判"两边都改"的唯一来源）：少几条 ⇒ 排在上限之外那些
//     "上游也改了"的文件被判成本地改动而保留 ⇒ 更新的还是新旧混装；
//   - 删除动作：少几条 ⇒ 上游删掉的源码留在活树上、引用方已更新 ⇒ undefined / redeclared。
//
// tree 清单没有这个上限：GitLab 分页取全、缺一页即整体报错（见 UpstreamTree），GitHub 一次
// 返回全树。路径 → blob SHA 逐文件一比就是全量，成本是**多读一份清单**，而且只在真的截断时
// 才付（一次更新里同一份清单会被要好几遍，SHA 不可变、命中进程内缓存）。
//
// 顺带比 compare 多一条好处：删除的判据变成"基线清单里有、目标清单里没有" —— 那才是上游
// 自己删的；玩家自建的文件（基线里从来没有）天然不会在这里变成删除动作。
//
// 第二个返回值 false 表示这次**补不了**（没有基线 / 任一份清单取不到或不完整 / 清单为空）。
// 此时调用方保持 compare 的结果并照实带着截断标记："查不出来"与"上游确实没动"必须分开，
// 拿一份可疑的清单去生成整批删除动作，比漏几条严重得多。第三个返回值是取清单时的原始错误
// （非致命，只用来把日志写清楚）。
func upstreamChangesFromTrees(ctx context.Context, client *http.Client, a API,
	baseline, target string) ([]FileChange, bool, error) {
	if strings.TrimSpace(baseline) == "" || strings.TrimSpace(target) == "" {
		return nil, false, nil
	}
	fetch := func(ref string) (map[string]string, error) {
		return UpstreamTree(ctx, client, a, ref, "server")
	}
	baseTree, err := fetch(baseline)
	if err != nil {
		return nil, false, err
	}
	// 目标清单在 Check 里刚被 DiffTextFiles 要过一遍（SHA 不可变 ⇒ 命中缓存），这里几乎不花钱。
	tipTree, err := fetch(target)
	if err != nil {
		return nil, false, err
	}
	// 任一侧空清单都不能当结论用：一次更新不可能把 server/ 整个删空，取到空一定是没取着。
	if len(baseTree) == 0 || len(tipTree) == 0 {
		return nil, false, nil
	}
	changes := make([]FileChange, 0, 64)
	// 与 compare 的 add() 同一道闸门（isServerPath 已含"退役导出"与 gmtool 的排除）：
	// 本地维护的运行时文件与本地专有目录永远不因上游的变动被写、被删。
	inScope := func(p string) bool {
		p = path.Clean(filepath.ToSlash(p))
		return p != "" && p != "." && isServerPath(p) && !localOnlyDir(p) && !localMaintained[p]
	}
	for p, sha := range tipTree {
		if !inScope(p) {
			continue
		}
		old, has := baseTree[p]
		switch {
		case !has:
			changes = append(changes, FileChange{Path: p, Action: ActionAdd})
		case old != sha:
			changes = append(changes, FileChange{Path: p, Action: ActionUpdate})
		}
	}
	for p := range baseTree {
		if !inScope(p) {
			continue
		}
		if _, has := tipTree[p]; !has {
			changes = append(changes, FileChange{Path: p, Action: ActionDelete})
		}
	}
	sort.Slice(changes, func(i, j int) bool { return changes[i].Path < changes[j].Path })
	return changes, true, nil
}

// downloadAttempts 是单个文件的下载尝试次数（只对网络类错误重试）。
const downloadAttempts = 4

// downloadBackoffBase 是重试等待的基数（第 n 次失败后等 base<<(n-1)）。
// 独立成变量是为了让测试把它设为 0，避免每个用例白等十几秒。
var downloadBackoffBase = time.Second

// downloadWorkers 是并行下载文件的并发数。
//
// 原本是"串行 + 每文件 120ms 间隔"：一次更新可能有上百个文件，每个文件的网络
// 往返（直连海外 GitLab 实测单次 RTT 2~4s）在串行下被逐个吃掉，总耗时 ≈ 文件数 × RTT。
// 改成有限并发后总耗时 ≈ 文件数 ÷ 并发 × RTT。并发取 4：既明显提速，又不至于把
// 上游按 IP 的限流（玩家实测 HTTP 429）打爆——429 由 rateGate 统一刹车。
var downloadWorkers = 4

// downloadRateLimitWait 是收到 429/503 且上游没给 Retry-After 时的等待时间。
var downloadRateLimitWait = 20 * time.Second

// downloadRateLimitMaxWait 是"限流等待还能自动重试"的上限。
//
// 超过它就**不再重试**，直接把上游给的重置时刻报给玩家：downloadAttempts=4 次重试
// 每次最多等 5 分钟，会把玩家在进度条上钉 20 分钟，最后还是失败。等一小时能好，
// 就该让玩家现在就知道（并去换源），而不是先陪我们等 20 分钟。
var downloadRateLimitMaxWait = 2 * time.Minute

// retryAfterOf 解析响应里的 Retry-After（GitHub/GitLab 的秒数形态与 HTTP 日期形态都认）。
//
// 这里**不**对结果设上限：上限在用的地方分别定（下载路径是 downloadRateLimitMaxWait，
// 超过它就不再自动重试而是如实报错）。在这里截断的话，文案会说"等 5 分钟"，
// 而配额其实要一小时后才重置 —— 报错必须说真话。
func retryAfterOf(resp *http.Response) time.Duration {
	v := strings.TrimSpace(resp.Header.Get("Retry-After"))
	if v == "" {
		return 0
	}
	if secs, err := strconv.Atoi(v); err == nil && secs > 0 {
		return time.Duration(secs) * time.Second
	}
	if t, err := http.ParseTime(v); err == nil {
		if d := time.Until(t); d > 0 {
			return d
		}
	}
	return 0
}

// rateLimitedError 表示上游限流（HTTP 429/503），wait 是上游要求等待的时长。
// 通过 %w 挂在错误链上，让日志/界面能区分"限流"与其他下载失败。
type rateLimitedError struct{ wait time.Duration }

func (e *rateLimitedError) Error() string {
	return fmt.Sprintf("上游限流（等待 %s）", e.wait)
}

// rateGate 是并发下载之间共享的限流闸门。
//
// 直连上游对 raw 端点按 IP 限流（玩家实测 HTTP 429）：4 路并发全速打过去，比原来
// 串行更容易提前顶到阈值。所以任一任务收到 429/503 后，把闸门锁到冷却结束；其余
// 任务在发起下一次请求前都要先过闸门，避免"多路并发 + 各自重试"把限流打得更狠。
type rateGate struct {
	mu    sync.Mutex
	until time.Time
}

// park 记录一次限流：从此刻起冷却 d（取更晚的截止，避免提前放行）。
func (g *rateGate) park(d time.Duration) {
	g.mu.Lock()
	if t := time.Now().Add(d); t.After(g.until) {
		g.until = t
	}
	g.mu.Unlock()
}

// wait 阻塞直到冷却结束；ctx 取消时立即返回错误。
func (g *rateGate) wait(ctx context.Context) error {
	for {
		g.mu.Lock()
		until := g.until
		g.mu.Unlock()
		if d := time.Until(until); d > 0 {
			select {
			case <-ctx.Done():
				return ctx.Err()
			case <-time.After(d):
			}
			continue
		}
		return nil
	}
}

// downloadFile 下载单个文件到 dst（先写 .part 再改名，避免半截文件）。
//
// 带重试与断点续传。为什么需要：更新里可能有 300MB 级的配置（`configs/equipment-full.data`
// 实测 326MB），一次 GET 很容易在中途被服务端或中间层掐断（玩家实测 HTTP 500），而失败会把
// 整次更新整体回滚掉。所以这里失败时**保留 .part**，下一次用 `Range` 从断点继续写；
// 404 这类确定性错误不重试，直接上报。
func downloadFile(ctx context.Context, client *http.Client, a API, p, ref, dst string) error {
	return downloadFileGated(ctx, client, a, p, ref, dst, nil)
}

// downloadFileGated 与 downloadFile 相同，但请求前先过 rateGate；收到 429/503 时
// 把闸门锁到冷却结束再重试。多路并发下，一个任务被限流时其余任务也停下来，
// 避免"多路并发 + 各自重试"把上游按 IP 的限流打得更狠（玩家实测 HTTP 429）。
func downloadFileGated(ctx context.Context, client *http.Client, a API, p, ref, dst string, gate *rateGate) error {
	u := a.rawURL(p, ref)
	var lastErr error
	var pending time.Duration
	for attempt := 1; attempt <= downloadAttempts; attempt++ {
		if gate != nil {
			if err := gate.wait(ctx); err != nil {
				return ctx.Err()
			}
		}
		if attempt > 1 {
			wait := time.Duration(1<<uint(attempt-1)) * downloadBackoffBase // 1x / 2x / 4x…
			if wait > 30*time.Second {
				wait = 30 * time.Second
			}
			if pending > 0 {
				wait = pending // 上一轮是 429/503：按上游要求的间隔等
			}
			if wait > 0 {
				select {
				case <-ctx.Done():
					return ctx.Err()
				case <-time.After(wait):
				}
			}
		}
		fatal, retryAfter, err := downloadOnce(ctx, client, u, p, ref, dst)
		if err == nil {
			return nil
		}
		lastErr = err
		if fatal {
			return err
		}
		if gate != nil && retryAfter > 0 {
			gate.park(retryAfter) // 让其余并发任务一起冷却
		}
		pending = retryAfter
	}
	err := fmt.Errorf("%w（已重试 %d 次；半截文件保留在 %s.part，重试会从断点续传）",
		lastErr, downloadAttempts, dst)
	return err
}

// downloadOnce 尝试下载一次。fatal=true 表示该错误不可重试（上游不存在、本地写入失败等）；
// retryAfter>0 表示上游要求等这么久再试（HTTP 429/503 的 Retry-After）。
func downloadOnce(ctx context.Context, client *http.Client, u, p, ref, dst string) (
	fatal bool, retryAfter time.Duration, err error) {
	tmp := dst + ".part"
	var offset int64
	if st, statErr := os.Stat(tmp); statErr == nil {
		offset = st.Size()
	}
	req, err := http.NewRequestWithContext(ctx, http.MethodGet, u, nil)
	if err != nil {
		return true, 0, err
	}
	if offset > 0 {
		req.Header.Set("Range", fmt.Sprintf("bytes=%d-", offset))
	}
	resp, err := client.Do(req)
	if err != nil {
		// 直连失败：尝试 Windows 系统代理一次（与 fetchJSON 相同的兜底）。
		if proxyResp, proxyErr := proxyFallbackDo(ctx, req, client.Timeout); proxyErr == nil {
			resp = proxyResp
		} else if !errors.Is(proxyErr, errNoSystemProxy) {
			return false, 0, fmt.Errorf("下载 %s 失败：%w（系统代理重试亦失败：%v）", p, err, proxyErr)
		} else {
			return false, 0, fmt.Errorf("下载 %s 失败：%w", p, err)
		}
	}
	defer resp.Body.Close()
	switch resp.StatusCode {
	case http.StatusOK:
		// 服务端忽略了 Range：只能从头写，先清掉已有的半截文件
		if err := os.Remove(tmp); err != nil && !os.IsNotExist(err) {
			return true, 0, err
		}
	case http.StatusPartialContent:
		// 正常续传，追加写
	case http.StatusNotFound:
		return true, 0, fmt.Errorf("上游不存在该文件：%s（%s）", p, ref)
	case http.StatusForbidden, http.StatusTooManyRequests,
		http.StatusUnavailableForLegalReasons, http.StatusServiceUnavailable:
		// 403/451 要看响应里的信号才能定性（见 httpfail.go）：**限流**才重试，
		// 单纯被拒绝（WAF/防盗链/需要登录）重试没有意义。429/503 上游已明说要等。
		ri := readRateInfo(resp, readBodySnippet(resp.Body))
		noteQuota(u, ri)
		if ri.Status == http.StatusServiceUnavailable || ri.rateLimited() {
			wait := ri.waitHint()
			if wait <= 0 {
				wait = downloadRateLimitWait
			}
			if wait > downloadRateLimitMaxWait {
				// 等不起（例如配额要一小时后才重置）：如实报出来，让玩家去换源。
				return true, 0, describeHTTPFailure(u, ri)
			}
			return false, wait, fmt.Errorf("下载 %s 失败：HTTP %d（上游限流，稍后自动重试）: %w",
				p, ri.Status, &rateLimitedError{wait})
		}
		return true, 0, describeHTTPFailure(u, ri)
	case http.StatusRequestedRangeNotSatisfiable:
		// 416：请求的 Range 起点已超出资源长度 —— 说明 .part 已经是**完整**文件，只是上一次
		// 在 os.Rename 那一步失败了（Windows 上目标被占用/共享冲突）。此时继续"续传"只会
		// 一直发同一个不可能满足的请求，四次重试全废、文件永远落不了地，玩家只能自己去删
		// update-cache（审计用"完整 .part + 416"复现）。
		// 处理：把这唯一的残余 .part 直接清掉，返回可重试错误 —— 下一次就是干净的整份下载。
		_ = os.Remove(tmp)
		return false, 0, fmt.Errorf("下载 %s 失败：HTTP 416（续传起点超出文件长度，"+
			"已清掉本地的完整残片，下次将重新完整下载）", p)
	default:
		return false, 0, fmt.Errorf("下载 %s 失败：HTTP %d", p, resp.StatusCode)
	}
	if err := os.MkdirAll(filepath.Dir(dst), 0o755); err != nil {
		return true, 0, err
	}
	f, err := os.OpenFile(tmp, os.O_CREATE|os.O_WRONLY|os.O_APPEND, 0o644)
	if err != nil {
		return true, 0, err
	}
	if _, err := io.Copy(f, resp.Body); err != nil {
		_ = f.Close()
		// 保留 .part：下一次尝试从断点继续
		return false, 0, fmt.Errorf("写入 %s 失败：%w", p, err)
	}
	if err := f.Close(); err != nil {
		return true, 0, err
	}
	if err := os.Rename(tmp, dst); err != nil {
		return true, 0, err
	}
	return true, 0, nil
}

// Check 检查上游是否有新提交，并列出需要应用的 server/ 变更。
// 尚无基线（首次使用或更换了源/分支）时返回 NoBaseline=true，由界面引导建立基线。
//
// 只打**唯一**的源：业主 2026-10-07 已移除"自动回退备用源"（Options.Fallback 与整轮换源
// 重取那条路已删除）。这个源失败就如实报错（见 describeCheckFailure），绝不静默换源。
func Check(ctx context.Context, opt Options) (CheckResult, error) {
	res, err := checkOne(ctx, opt, opt.endpoint(), opt.branch())
	if err != nil {
		return res, describeCheckFailure(opt.endpoint(), opt.branch(), err)
	}
	return res, nil
}

// classifyForSources 给 sources 的失败记录一个**按哨兵**而不是按文案的类别。
//
// 为什么不能只靠 sources.Classify 的文本判据：限流（403 配额）与被拒绝（403 WAF）在
// 文案里都带 "HTTP"，会被归成同一类 KindHTTP；而这两件事对玩家的含义完全不同（配额按
// 站点+IP 算、等一会儿就好；被拒则是这个站点本身在挡，重试没有意义）。报错文案要据此分岔，
// 所以类别必须在这里说准。
func classifyForSources(err error) string {
	switch {
	case errors.Is(err, ErrRateLimited):
		return sources.KindRateLimit
	case errors.Is(err, ErrUpstreamDenied):
		return sources.KindBlocked
	default:
		return sources.Classify(err)
	}
}

// ClassifyForSources 导出 classifyForSources，供包外调用方（selfupdate 的清单请求等）复用
// 同一套分类口径 —— 否则同一份 403 在两个功能里会显示成两种原因。
func ClassifyForSources(err error) string { return classifyForSources(err) }

// HTTPFailureError 把一次非 2xx 响应翻译成与更新流程同一口径的人话（含限流/配额细节）。
//
// 供包外调用方复用（selfupdate 的 version.json 请求等）：它们同样打 GitHub/GitLab，
// 同样会撞上同一份配额，报错口径必须一致，否则玩家在「设置」页看到的说法会和更新页打架。
func HTTPFailureError(u string, resp *http.Response, body []byte) error {
	return describeHTTPFailure(u, readRateInfo(resp, body))
}

// describeCheckFailure 把"单源检查失败"翻译成**可执行的人话**。
//
// 为什么需要它（2026-10-05 业主口径：不许裸 HTTP 404）：更新页直接显示 err.Error()，
// 而底层抛上来的是"读取上游提交失败：该源上没有这个资源（HTTP 404…）"这种
// "半句人话 + 状态码"的东西；没有备用源时，玩家连"下一步该做什么"都看不到。
//
// 文案里刻意**不出现「备用源」三个字**：自动回退功能已按业主 2026-10-07 要求整体移除
// （update-state / Options 里都没有那个字段了），提它只会把玩家指去改一个不存在的设置项。
func describeCheckFailure(endpoint, branch string, err error) error {
	// 限流/配额时不能指路"检查网络后重试"：那不是玩家此刻的处境（源是好的），重试也不会有
	// 不同结果。这里给出此刻真能做的两件事：等重置，或换到**另一个站点**的源。
	if errors.Is(err, ErrRateLimited) {
		return fmt.Errorf(
			"取不到服务端源码清单：源 %s（%s，分支 %s）被上游限流。\n"+
				"  处理：① 按上面那行给出的重置时刻稍后再试 —— 未登录的接口配额按 IP 每小时重置，"+
				"这期间重试结果一样；② 在设置文件 launcher.settings.json 的 update 段改 endpoint，"+
				"换一个**另一个站点**的源（同址的镜像共用同一份配额，换过去没用）。\n"+
				"  原始信息：%w",
			sources.Label(endpoint), endpoint, branch, err)
	}
	// 被直接拒绝（403 且没有限流信号）：同样不能指路"重试"——上游明确在拒，重试不会有不同结果。
	if errors.Is(err, ErrUpstreamDenied) {
		return fmt.Errorf(
			"取不到服务端源码清单：源 %s（%s，分支 %s）被上游直接拒绝。\n"+
				"  处理：① 在 launcher.settings.json 的 update 段改 endpoint（换成另一个站点的源）；"+
				"② 若开着代理或安全软件，确认它放行该站点；"+
				"③ 启动器不会对这类拒绝重试，反复点击没有意义。\n"+
				"  原始信息：%w",
			sources.Label(endpoint), endpoint, branch, err)
	}
	return fmt.Errorf(
		"取不到服务端源码清单：源 %s（%s，分支 %s）取不到。\n"+
			"  处理：① 检查网络后重试；② 在启动器设置文件 launcher.settings.json 的 update 段改 branch"+
			"（服务端仓库的默认分支是 main）或 endpoint；"+
			"③ 确认该仓库里确实存在这个分支、且已发布 tools/manifest.json。\n"+
			"  原始信息：%w",
		sources.Label(endpoint), endpoint, branch, err)
}

// checkOne 对着**一个**源完成一次检查（compare / tree / 基线判断都在这里）。
//
// 与 Check 的分工：本函数不知道"备用源"的存在，只负责把给定的源查清楚 —— 这样"整轮
// 换源重取"才能保证结果里不混两个源的提交与文件。
func checkOne(ctx context.Context, opt Options, endpoint, branch string) (CheckResult, error) {
	// Commits/Files 必须初始化为空 slice：Go 未赋值的 slice 序列化为 JSON null，
	// 前端 res.commits.length / res.files.length 会直接抛 "Cannot read properties of null"。
	res := CheckResult{
		Endpoint: endpoint,
		Branch:   branch,
		Commits:  []Commit{},
		Files:    []FileChange{},
	}
	a, err := apiBase(res.Endpoint)
	if err != nil {
		return res, err
	}
	client := nethealth.Client(60 * time.Second)

	// 目标 ref：默认是跟随分支（取它的最新提交）；TargetRef 非空时改用它 —— 回退就靠这个
	// （可以是某个提交 SHA 或标签名，指向比基线更旧的提交）。
	target := res.Branch
	if ref := strings.TrimSpace(opt.TargetRef); ref != "" {
		target = ref
	}
	remote, err := latestCommit(ctx, client, a, target)
	if err != nil {
		return res, err
	}
	res.Remote = remote
	res.TargetRef = target

	st, _ := LoadState(opt.Root)
	res.Baseline = strings.TrimSpace(st.BaselineSHA)
	if res.Baseline == "" || !sameSource(st, res.Endpoint, res.Branch) {
		res.NoBaseline = true
		return res, nil
	}
	if strings.EqualFold(remote.SHA, res.Baseline) {
		// 已是最新：仍做一次文本类 tree 对账，把"基线已推进但文件缺失/不一致"的历史漏网
		// 就地补上 —— 1.4.6 时代被 compare 截断丢掉配置的玩家，基线停在最新提交上，
		// 若这里直接返回，升级到新启动器后点"检查更新"也永远发现不了缺失的文件。
		// 命中时按"需要修复"返回：界面看到待应用文件，Apply 走正常流程补齐（基线不变）。
		// 传提交 SHA 而不是分支名：SHA 不可变，能命中进程内清单缓存（一次更新要拉三次）。
		treeFiles, degraded, err := DiffTextFiles(ctx, client, a, remote.SHA, opt.Root)
		if err != nil {
			return res, err
		}
		res.TreeDegraded = degraded // 清单截断：这次自愈查不了，如实标记
		if len(treeFiles) > 0 {
			res.HasUpdate = true
			res.Files = MergeChanges(treeFiles, nil)
		}
		return res, nil
	}
	res.HasUpdate = true
	commits, cmpFiles, ignored, diffsTruncated, err := compare(ctx, client, a, res.Baseline, remote.SHA, false)
	if err != nil {
		return res, err
	}
	// 反向请求（目标不是基线的后代 —— 「回退服务端」与「切到旧版本」都是这个形态）在默认三点
	// 比较上是**全空**的：判据就是"提交与变更一条都没有"，因为只要目标上有任何基线没有的东西，
	// commits 至少有一笔（2026-10-12 实测，证据写在 compareURL 的注释里）。
	//
	// 空在这里不是"上游没改动"：删除动作与 UpstreamTouched 只有 compare 这一个来源，回空就等于
	//   - 新一代新增的源码不会被删掉（引用方已回退 ⇒ undefined / redeclared ⇒ 更新完编译失败）；
	//   - UpstreamTouched 是空集 ⇒ localguard 把所有本地改动判成"无冲突"整批保留（停在新一代）。
	// 所以补一次两点比较把两样都拿回来。多出来的是一个请求，且只在回退这条人工路径上发生。
	// 正向不补：基线是目标祖先时两点≡三点，而改写过的历史用两点会多报删除，方向上更危险。
	if len(commits) == 0 && len(cmpFiles) == 0 && ignored == 0 {
		commits, cmpFiles, ignored, diffsTruncated, err = compare(ctx, client, a, res.Baseline, remote.SHA, true)
		if err != nil {
			return res, err
		}
		if opt.Log != nil && (len(cmpFiles) > 0 || ignored > 0) {
			opt.Log.Info("目标 %s 不是当前基线的后代（回退/切换旧版本），已按两点比较重取差异：server/ 下 %d 个文件",
				remote.ShortSHA, len(cmpFiles))
		}
	}
	res.DiffsTruncated = diffsTruncated
	// 文本类文件的清单改用"上游 tree vs 本地内容"比对：compare 的 diffs 有数量上限，
	// 超出部分被静默丢弃，漏下的文件永远更新不到（玩家就会卡在"代码对不上、编译失败"
	// 或"配置没下到、启动即崩"）。compare 的结果只保留删除动作。
	treeFiles, degraded, err := DiffTextFiles(ctx, client, a, remote.SHA, opt.Root)
	if err != nil {
		return res, err
	}
	res.TreeDegraded = degraded
	// compare 那份 diffs 到了上限 ⇒ 它给的两样残缺的东西必须补齐，否则漏判照旧：
	// UpstreamTouched 少几条 ⇒ 排在上限之外的"上游也改了"被判成本地改动而保留（新旧混装）；
	// 删除动作少几条 ⇒ 上游删掉的源码留在活树上。这里改拿两份完整清单自己比。
	//
	// degraded 时不补：那是**目标清单本身**没取全（GitHub 的 git/trees 返回 truncated），
	// 再要一遍还是要不到，白烧一次分页。
	if diffsTruncated && !degraded {
		healed, ok, herr := upstreamChangesFromTrees(ctx, client, a, res.Baseline, remote.SHA)
		if ok {
			cmpFiles = healed
			res.DiffsHealed = true
			if opt.Log != nil {
				opt.Log.Info("上游变更达到 compare 接口上限（%d 条），已改用「基线清单 vs 目标清单」逐文件比对补齐：本次上游动过 server/ 下 %d 个文件",
					CompareDiffLimit, len(cmpFiles))
			}
		} else if opt.Log != nil {
			// 补不上不是"没问题"：清单仍是残缺的那一份，截断标记留着，界面/日志据此提示。
			msg := "基线为空或清单为空"
			if herr != nil {
				msg = herr.Error()
			}
			opt.Log.Warn("上游变更达到 compare 接口上限（%d 条），且这次没能用完整清单补齐（%s）：变更清单可能少几条",
				CompareDiffLimit, msg)
		}
	}
	// 只有走到这里（基线 != 目标）才有"上游本次改动"可言：记下来给 localguard 判定
	// "两边都改"用。上面那个"已是最新"的分支不会填它 —— 那时清单全部来自 tree 全量对账，
	// 差异 100% 是本地改动（详见 UpstreamTouched 的注释）。
	// 回退那一路也填得到：上面刚按两点比较重取过，不然是空集，localguard 会把整批本地改动
	// 判成"无冲突"而保留在新一代上。
	res.UpstreamTouched = make(map[string]bool, len(cmpFiles))
	for _, c := range cmpFiles {
		res.UpstreamTouched[path.Clean(filepath.ToSlash(c.Path))] = true
	}
	res.Commits, res.Ignored = commits, ignored
	res.Files = MergeChanges(treeFiles, cmpFiles)
	return res, nil
}

// SetBaselineNow 把上游当前提交记录为基线（首次使用/切换源后"以此为起点"）。
func SetBaselineNow(ctx context.Context, opt Options) (Commit, error) {
	a, err := apiBase(opt.endpoint())
	if err != nil {
		return Commit{}, err
	}
	client := nethealth.Client(60 * time.Second)
	remote, err := latestCommit(ctx, client, a, opt.branch())
	if err != nil {
		return Commit{}, err
	}
	if err := SetBaseline(opt.Root, opt.endpoint(), opt.branch(), remote.SHA); err != nil {
		return Commit{}, err
	}
	return remote, nil
}

// SyncKind 说明"这一次同步"是玩家要的哪一种 —— 只影响**源还没有基线时**怎么办。
type SyncKind int

const (
	// SyncToLatest：玩家要求**同步到当前跟随源的最新**（「应用更新」update.apply、
	// 「更新到最新」update.switch 勾选跟随最新）。这种意图下没有基线可以自动建立起点：
	// 玩家要的就是"把这台机器收敛到这个源的最新"，而不是再点一次「以此为起点」。
	SyncToLatest SyncKind = iota
	// SyncToCommit：玩家指定了要切换/回退到的某个提交（update.switch 取消勾选跟随最新）。
	// 目标不是"最新"，玩家也从没说过"当前本地状态就是这个源的最新"，所以必须仍然由
	// 「以此为起点」（update.baseline → SetBaselineNow）显式建立 —— 自动建起点会把
	// state.go 顶部那段审计警告重新引回来：本地明明落后（甚至来自另一个仓库），却被记成"已同步"，
	// 此后删除与二进制回退永远不会发生，切换版本永远做不成。
	SyncToCommit
)

// CheckForSync 是 Check 加上"源还没有基线时怎么办"这一件事，供**显式同步动作**调用。
//
// 背景（业主 2026-10-06 现场 00:14）：他在设置里跟随的源换了（update-state.json 里那条基线属于
// 旧源 gitgud.io/fuckworld/115，现在跟随改名后的缺省源 KinkOwO/115），点「更新到最新」得到的是
// 一句「尚未建立更新基线，请先点「以此为起点」」—— 玩家要的明明是更新，却被顶回一个"再做一步"的
// 死路。改名同源（config.SameUpdateRepo）能救的只是"同一个仓库改名"，真的换过地址的存量状态救不了。
//
// 所以这里给 **SyncToLatest** 补一条直路：当前跟随的源没有基线时，先用 SetBaselineNow
// （与界面「以此为起点」按钮**同一份实现**，不另写一份）把当前状态记为起点，再检查一次，
// 让调用方在**同一次点击**里继续同步（checkOne 在"基线 == 远端"时会做一次文本类内容对账，
// 本地对不上的文本文件会在这一次就地下载覆盖，所以这不是"只建基线、什么都不干"）。
//
// SyncToCommit 一律保持原样返回 NoBaseline：调用方照旧提示「请先点「以此为起点」」。
//
// 返回的 established 报告这次是否**由本函数**建立了基线（调用方据此措辞；false = 沿用原判据）。
// 建立基线失败时把原始错误带出来（调用方要能原样展示"为什么这一步也没成"）。
func CheckForSync(ctx context.Context, opt Options, kind SyncKind) (res CheckResult, established bool, err error) {
	res, err = Check(ctx, opt)
	if err != nil || !res.NoBaseline || kind != SyncToLatest {
		return res, false, err
	}
	// 基线落在**实际提供结果的源**上（Check 可能已整轮改用备用源）：否则再检查一次时
	// sameSource 会拿主源地址与备用源地址比，照样判"没有基线"。分支同理用结果里那个。
	baseOpt := opt
	baseOpt.Endpoint, baseOpt.Branch = res.Endpoint, res.Branch
	c, err := SetBaselineNow(ctx, baseOpt)
	if err != nil {
		return res, false, fmt.Errorf("该更新源还没有基线，且把当前状态记为起点失败：%w", err)
	}
	if opt.Log != nil {
		// 现场取证口径（业主 2026-10-06）：这句话必须出现在日志里，玩家才看得出"启动器替我做了
		// 什么、为什么接着往下走"，而不是又被顶回一句"请先点「以此为起点」"。
		opt.Log.Info("该更新源还没有基线：已把当前状态设为起点（%s · %s），继续同步…",
			c.ShortSHA, sources.Label(res.Endpoint))
	}
	// 重新检查一次：对着**刚记下基线的那个源**再查（Check 可能整轮改用过备用源，换回主源又会判成
	// "没有基线"）。这次走的是"有基线"的正常路径（含"基线 == 远端"时的文本类内容对账）。
	// 代价只有这一次点击里的第二次检查，而且只在"确实没有基线"这条罕见路径上发生。
	res2, err := Check(ctx, baseOpt)
	if err != nil {
		return res2, true, err
	}
	return res2, true, nil
}

// ApplyResult 描述一次应用的结果。
type ApplyResult struct {
	Added      int    `json:"added"`
	Updated    int    `json:"updated"`
	Deleted    int    `json:"deleted"`
	Unchanged  int    `json:"unchanged"`  // 落到活树时本来就已经是目标内容/本来就不在的文件
	Reconciled int    `json:"reconciled"` // 对账阶段补取的漏网文件数
	Backup     string `json:"backup"`
	NewSHA     string `json:"new_sha"`
	Skipped    bool   `json:"skipped"` // server/ 之外没有可应用变更时

	// Cleaned 是落地成功之后清掉的过期资源（本次修订的暂存目录、其它修订的暂存目录、
	// 旧 update-cache），供日志与排查使用。失败时必然为空：失败什么都不删。
	Cleaned []string `json:"cleaned,omitempty"`

	// Preserved 是本次为保护本地改动而放过的文件（见 localguard.go）：它们没有被覆盖、
	// 也没有被删除。逐条带路径、动作与原因，供日志、报告与排查使用。
	Preserved []PreservedFile `json:"preserved,omitempty"`

	// Aligned 是本次"两边都改"的冲突文件（见 localguard.go）：本地版未保留，改为对齐
	// 上游目标版本；本地版在落地前已整体备份进 update-backup/<时间戳>/。
	Aligned []string `json:"aligned,omitempty"`
}

// Apply 应用 CheckResult 中的 server/ 变更。
//
// 现在它等价于"**立刻**暂存（全部下到 runtime/update-staging/<sha>/，活树不动）+ 立刻落地
// （本地复制，带逐文件备份与整体回滚）"：语义与从前一致（成功返回 = 本地与上游一致、
// 失败 = 活树与更新前一致、基线不推进），耗时却不再与网络缠在一起 —— 中途失败时活树从未被碰过。
//
// 保留这个入口是为了 sourcecheck.Restore 这类"定点修复"调用方与既有单测；
// **更新页那条路不走它**：先 Stage，再由会话空闲钩子做 ApplyStaged（见 cmd/launcher/main.go）。
func Apply(ctx context.Context, opt Options, res CheckResult) (ApplyResult, error) {
	stage, err := Stage(ctx, opt, res)
	if err != nil {
		return ApplyResult{NewSHA: res.Remote.SHA}, err
	}
	return ApplyStaged(ctx, opt, res, stage)
}

// jsonBodyLimit 是 JSON 响应体的读取上限。
//
// 为什么要有上限：先前这里是无限读，一个卡住的连接能把整个更新流程的内存吃光。
// 32MB 远高于实测最大的响应（GitHub 的 git/trees 全量清单约 7MB，超过它上游会回
// truncated=true，见 ErrTreeTruncated），因此不会截断正常响应。
const jsonBodyLimit = 32 << 20

// retryAttemptTimeouts 是每次尝试各自的请求上限（含读 body）。
//
// 为什么要逐次放宽而不是给一个固定值：gitgud.io 的两种坏情况形态不同 ——
//   - 偶发挂死：某一页迟迟不吐 body。固定 60 秒上限的话，一次挂死就白等满 60 秒
//     （实网实测 UpstreamTree 就是这么在 83 秒里死掉的：Client.Timeout ... while reading body）。
//     第一趟给 20 秒，挂死能被快速放弃并立刻重试。
//   - 稳定地慢：上游确实需要 30 秒才吐完。这时一个固定小上限会让三次尝试全部失败，
//     反而不如原来的 60 秒 —— 所以后两趟给更长的窗口。
var retryAttemptTimeouts = []time.Duration{20 * time.Second, 45 * time.Second, 90 * time.Second}

// 两处 404 各说各的话（业主 2026-10-05 口径：不许把裸状态码甩给玩家），但重试与闸门只留
// 一份 —— 所以 404 的文案由调用方以函数交进来。
//
// errNoResourceTree 这个哨兵存在的原因：清单那句 404 本身已经把方向指清了（多半是设置里的
// 分支在服务端仓库不存在），调用方要靠它判断**别再套**一层"获取上游文件清单失败" —— 套上去
// 反而像启动器自己出了错。
var (
	errNoResourceGeneral = errors.New("该源上没有这个资源（HTTP 404：分支或提交不存在、或仓库地址写错）")
	errNoResourceTree    = errors.New("当前源上没有这个文件或分支（HTTP 404：可能是分支名写错，或该源还没发布这份清单）")
	notFoundGeneral      = func(string) error { return errNoResourceGeneral }
	notFoundTree         = func(u string) error { return fmt.Errorf("%w：%s", errNoResourceTree, u) }
)

// fetchOnce 发一次 GET，并把响应体**完整读回来**，连同状态码、响应头与限流信息一起返回。
//
// 有两件事必须留在"一次尝试的内部"，都不是风格选择：
//
//  1. 读 body 在这一层：http.Client.Timeout 覆盖的是"含读 body"的整个请求，而 gitgud.io
//     慢就慢在 body（响应头立刻到、ReadAll 能卡 60 秒以上）。把 ReadAll 交给调用方，重试
//     循环就看不见那次超时 —— 实网实测这样改之前仍然在 35 秒处失败。
//  2. 在途名额（apiAcquire）只在这一趟真正在飞的期间持有：闸门容量是 apiMaxInFlight，而
//     清单分页是启动器最大的并发源（treePageWorkers 8 > 闸门 4，apibudget_test 钉着这条）。
//     若把名额提到重试循环外面，一次挂死的页会在"退避 + 下一趟"期间一直占着名额，等于把
//     并发度从 4 压到 3；四页同时打嗝时并发度归零 —— 用重试换来的抗抖动会被闸门自己吃掉。
//     放在趟内，800ms×i 的退避就不占名额。
//
// 响应头要一起带出去：GitLab 的分页元信息（X-Total-Pages）只在头上，而
// http.Response.Header 在 Body 关闭后仍然可读。rateInfo 是 403/配额分类的输入
// （readRateInfo 要 *http.Response 与 body），所以只能在这里就地算好并顺手记进进程内。
func fetchOnce(ctx context.Context, client *http.Client, u string, limit int64) (int, []byte, http.Header, rateInfo, error) {
	release, err := apiAcquire(ctx, u)
	if err != nil {
		return 0, nil, nil, rateInfo{}, err
	}
	defer release()

	req, err := http.NewRequestWithContext(ctx, http.MethodGet, u, nil)
	if err != nil {
		return 0, nil, nil, rateInfo{}, err
	}
	resp, err := client.Do(req)
	if err != nil {
		// 直连（含环境变量代理）失败：尝试 Windows 系统代理一次 —— GitHub 镜像等海外源
		// 在国内网络下直连不通、而系统代理又只配在注册表里（不进环境变量）的常见场景。
		proxyResp, proxyErr := proxyFallbackDo(ctx, req, client.Timeout)
		if proxyErr != nil {
			if errors.Is(proxyErr, errNoSystemProxy) {
				return 0, nil, nil, rateInfo{}, fmt.Errorf("无法连接更新源：%w", err)
			}
			return 0, nil, nil, rateInfo{}, fmt.Errorf("无法连接更新源：%w（系统代理重试亦失败：%v）", err, proxyErr)
		}
		resp = proxyResp
	}
	defer resp.Body.Close()
	body, readErr := io.ReadAll(io.LimitReader(resp.Body, limit))
	ri := readRateInfo(resp, body)
	noteQuota(u, ri)
	if readErr != nil {
		return resp.StatusCode, nil, resp.Header, ri, readErr
	}
	// 状态码判断留给 getJSONAs：那里才分得清"确定性错误（不重试）"与"传输层错误（重试）"。
	// 在这里把 404 变成 error，重试循环就会把它当成网络抖动、白等三轮。
	return resp.StatusCode, body, resp.Header, ri, nil
}

// attemptClient 复用同一个 Transport（连接池与分阶段超时都在那里），只换整体上限。
func attemptClient(client *http.Client, total time.Duration) *http.Client {
	if client.Timeout == total {
		return client
	}
	return &http.Client{Timeout: total, Transport: client.Transport}
}

// getJSON 是 fetchOnce 之上的逐次放宽重试，只重试**传输层与读 body 失败**。
//
// 为什么要重试：一次「检查更新」要串行发好几条请求（当前提交、server/ 文件树分页、
// compare 分页），任何一条出事就让整次检查作废，玩家看到的就是
// 「检查失败：context deadline exceeded」。状态码错误与 JSON 解析错误不重试：那些是
// 确定性的，重试只是让人多等一轮。整体 ctx 已经耗尽时也不再重试。
func getJSON(ctx context.Context, client *http.Client, u string) ([]byte, http.Header, error) {
	return getJSONAs(ctx, client, u, jsonBodyLimit, notFoundGeneral)
}

// getJSONAs 是 getJSON 的带读取上限与自定义 404 文案版本。
//
// 允许换 404 那句而不是共用一条：清单 404 与一般接口 404 给玩家的下一步不同（前者多半是
// 设置里的分支在服务端仓库不存在），但重试与闸门逻辑必须只有一份。
func getJSONAs(ctx context.Context, client *http.Client, u string, limit int64, notFound func(string) error) ([]byte, http.Header, error) {
	var lastErr error
	for i := range retryAttemptTimeouts {
		if i > 0 {
			// 线性退避：上游正在打嗝时连着撞同一面墙没有意义。此刻不持有在途名额。
			select {
			case <-ctx.Done():
				return nil, nil, lastErr
			case <-time.After(time.Duration(i) * 800 * time.Millisecond):
			}
		}
		code, body, hdr, ri, err := fetchOnce(ctx, attemptClient(client, retryAttemptTimeouts[i]), u, limit)
		if err == nil {
			switch code {
			case http.StatusOK:
				return body, hdr, nil
			case http.StatusNotFound:
				return nil, hdr, notFound(u)
			default:
				// 403/429/503 一律按统一口径分类（配额用尽 / 突发限流 / 被直接拒绝 / 源自己出错），
				// 而不是甩一句裸的 "HTTP 403"。
				return nil, hdr, describeHTTPFailure(u, ri)
			}
		}
		lastErr = err
		if ctx.Err() != nil {
			break
		}
	}
	return nil, nil, lastErr
}

// fetchJSON 取一个 JSON 接口并按统一口径报错。
//
// 四件事在这里收敛：
//  1. 每个请求先过该站点的在途闸门（apiGateFor），同一站点的并发被限制在 apiMaxInFlight；
//  2. 非 200 一律读一小段响应体与限流头（readRateInfo），据此把"配额用尽 / 突发限流 /
//     被直接拒绝 / 源自己出错"分开，给出各自可执行的文案（describeHTTPFailure），
//     而不是甩一句裸的 "HTTP 403"；
//  3. 把配额状态记进进程内（noteQuota），供"明知配额已尽就别再打装饰性请求"使用；
//  4. 传输层与读 body 的抖动由 getJSONAs 逐次放宽重试（见 retryAttemptTimeouts）。
func fetchJSON(ctx context.Context, client *http.Client, u string, out any) error {
	data, _, err := getJSONAs(ctx, client, u, jsonBodyLimit, notFoundGeneral)
	if err != nil {
		return err
	}
	return json.Unmarshal(config.TrimBOM(data), out)
}

// copyFile 把 src 复制到 dst，并保证 dst 的父目录存在。
//
// "先建父目录"这一句是 2026-09-23 玩家反馈的修复点：上游新提交一个**目录**（例如
// internal/legion/ 是本次新增的）时，该目录下的文件在我们的清单里全是"新增"，
// 而本地还没有那个目录 —— 直接 os.Create 会报
//
//	写入 server\work\dfo-lan\internal\legion\session_test.go 失败：open …:
//	The system cannot find the path specified.
//
// 整次更新随之回滚（回滚会删掉刚写的新文件），于是玩家怎么重试都拿不到新目录里的文件
// ——表现就是"仓库新增的文件夹会丢"。
func copyFile(src, dst string) error {
	if err := os.MkdirAll(filepath.Dir(dst), 0o755); err != nil {
		return err
	}
	in, err := os.Open(src)
	if err != nil {
		return err
	}
	defer in.Close()
	out, err := os.Create(dst)
	if err != nil {
		return err
	}
	if _, err := io.Copy(out, in); err != nil {
		out.Close()
		return err
	}
	return out.Close()
}

func fileExists(p string) bool {
	st, err := os.Stat(p)
	return err == nil && !st.IsDir()
}

func friendlyTime(s string) string {
	t, err := time.Parse(time.RFC3339, strings.TrimSpace(s))
	if err != nil {
		return s
	}
	return t.Local().Format("2006-01-02 15:04")
}
