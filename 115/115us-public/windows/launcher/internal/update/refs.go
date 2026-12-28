package update

import (
	"context"
	"fmt"
	"net/http"
	"net/url"
	"sort"
	"strings"
	"sync"
	"time"

	"dfolauncher/internal/nethealth"
)

// 本文件实现"更新通道 + 版本选择"（用户 2026-10-04 定义，针对**服务端源码仓库**）：
//
//	release —— 发布版本：仓库里的标签（v1.0、v1.2.3…），以及名字像 release/stable 的分支；
//	dev     —— 开发通道：仓库**默认分支（main）的提交记录**，每一笔提交都能单独切过去。
//
// 两条通道的清单都按提交时间**从新到旧**排列，第一项即"最新"，界面默认选它。
// 切换版本只是把"跟随目标"（settings 里的 update.branch）换成所选 ref，真正的文件同步仍走
// 既有的 Check/Apply（tree 内容比对 + compare 的删除动作），所以切到旧版本会把多余文件删掉、
// 内容按目标版本覆盖；切换成功后由调用方触发服务端重新编译。

// 通道标识。
const (
	// ChannelRelease 是发布通道（标签 / 发布分支）。
	ChannelRelease = "release"
	// ChannelDev 是开发通道（默认分支的提交记录）。
	ChannelDev = "dev"
)

// Channel 是一条更新通道的展示信息。
type Channel struct {
	ID    string `json:"id"`
	Label string `json:"label"`
	Hint  string `json:"hint"`
}

// Channels 返回两条通道（顺序即界面下拉顺序：发布在前，开发在后）。
func Channels() []Channel {
	return []Channel{
		{ID: ChannelRelease, Label: "Release · 发布版本", Hint: "仓库里的发布标签（如 v1.0.7）与 release/stable 分支，切换即回退到该发布版本"},
		{ID: ChannelDev, Label: "Dev · 开发分支提交", Hint: "默认分支（main）的提交记录，最新在最上面；选某一笔提交即切到那一次提交"},
	}
}

// IsChannel 校验通道标识。
func IsChannel(id string) bool {
	return id == ChannelRelease || id == ChannelDev
}

// RefEntry 是一个可切换的版本。
type RefEntry struct {
	Kind   string `json:"kind"` // branch | tag | commit
	Name   string `json:"name"` // 分支名 / 标签名；纯提交为空
	SHA    string `json:"sha"`
	Short  string `json:"short_sha"`
	Title  string `json:"title"`
	Author string `json:"author"`
	When   string `json:"when"` // 本地时间（展示用）
	// Latest 表示这是该通道里最新的一项（界面默认选中）。
	Latest bool `json:"latest"`
	// Current 表示这就是当前跟随/已同步的版本。
	Current bool `json:"current"`
	// Follow 表示切到它之后**继续跟随**该分支（dev 通道的最新一项就是这种：等于"跟随最新"），
	// 而不是把目标钉死在某次提交上。
	Follow bool `json:"follow"`

	// sortKey 是排序用的时间戳；不导出，所以不会进 JSON（界面拿 When 显示）。
	sortKey time.Time
}

// RefsResult 是界面一次要用的东西：当前状态 + 该通道的版本清单。
type RefsResult struct {
	Channel       string     `json:"channel"`
	DefaultBranch string     `json:"default_branch"`
	FollowRef     string     `json:"follow_ref"` // 当前跟随的 ref（分支/标签/SHA）
	Baseline      string     `json:"baseline"`   // 本地已同步到的上游提交
	Entries       []RefEntry `json:"entries"`
	HasMore       bool       `json:"has_more"`

	// BehindLatest 表示本地基线落后于本通道最新（上游又推了提交，本地还没更新）。
	// 这**不是回退**：界面只能据此提示"可更新到最新"，绝不能据此取消「跟随最新」勾选。
	BehindLatest bool `json:"behind_latest"`

	// FollowLatest 是持久化的"模式"（true=跟随最新；false=本地回退模式），由调用方从设置里填。
	FollowLatest bool `json:"follow_latest"`
}

// refEntry 从"提交信息"造条目（分页/排序共用）。
func makeRefEntry(kind, name, sha, short, title, author, when string) RefEntry {
	if short == "" && len(sha) >= 8 {
		short = sha[:8]
	}
	return RefEntry{Kind: kind, Name: name, SHA: sha, Short: short, Title: strings.TrimSpace(title), Author: author, When: when}
}

// refsCacheTTL 是"版本清单类"联网结果的进程内缓存有效期。
//
// 为什么需要（业主 2026-10-05 现场：更新动不动 403）：一次刷新里同一份清单会被要两遍 ——
// 更新页的版本下拉（update.refs）一遍，「检查更新」里解析"跟随最新"（resolveFollowRef →
// LatestRef）又一遍；而 Release 通道一遍就是 2 次接口调用，再加**每个标签一次**时间补齐。
// 未登录的 GitHub 配额只有 60 次/小时/IP（见 latestCommit 的注释），而且实测默认源已被改名
// （旧地址 301 → /repositories/<id>，**重定向那一跳也另算一次配额**）：一次刷新实际吃掉
// 8 次配额，60 次/小时只够点七八下。同一份清单要两遍，等于把配额再砍半。
//
// 只吸收"同一轮刷新 / 连点几下"的重复，取 30 秒；这不是数据缓存 —— 超过 30 秒一定真联网。
// 代价（明说）：刚发布的标签最多晚 30 秒被「跟随最新」看见（再点一次就会拿到）；
// 而"是否已是最新"这个**结论**从不来自这份缓存（那是提交订阅/最新提交与基线的比较）。
const refsCacheTTL = 30 * time.Second

// refsCacheEntry 是缓存里的一条：要么是版本清单（entries），要么是一个纯文本结果（text，
// 例如仓库默认分支名）。
type refsCacheEntry struct {
	entries []RefEntry
	text    string
	at      time.Time
}

var refsCache = struct {
	sync.Mutex
	m map[string]refsCacheEntry
}{m: map[string]refsCacheEntry{}}

// copyRefEntries 复制一份条目切片：缓存与调用方不能共享可变状态
// （调用方会往条目上写 Latest / Current / BehindLatest）。
func copyRefEntries(in []RefEntry) []RefEntry {
	if in == nil {
		return nil
	}
	out := make([]RefEntry, len(in))
	copy(out, in)
	return out
}

func refsCached(key string, now time.Time) (refsCacheEntry, bool) {
	refsCache.Lock()
	defer refsCache.Unlock()
	e, ok := refsCache.m[key]
	if !ok || now.Sub(e.at) > refsCacheTTL {
		return refsCacheEntry{}, false
	}
	e.entries = copyRefEntries(e.entries)
	return e, true
}

func refsCachePut(key string, e refsCacheEntry) {
	e.at = time.Now()
	e.entries = copyRefEntries(e.entries)
	refsCache.Lock()
	defer refsCache.Unlock()
	refsCache.m[key] = e
}

// resetRefsCache 只给测试用：清掉进程内的清单缓存。
func resetRefsCache() {
	refsCache.Lock()
	refsCache.m = map[string]refsCacheEntry{}
	refsCache.Unlock()
}

// RepoDefaultBranch 取上游仓库的默认分支（GitLab 的 project、GitHub 的 repo 都带该字段）。
// 取不到就回退 "main"：这只是"开发通道看哪个分支"的默认值，不值得为它让整个界面失败。
//
// 成功的答案进 30 秒缓存（见 refsCacheTTL）：这个值几乎不变，而每次打开更新页都要问一遍。
// **失败不进缓存** —— 一次偶发失败不该把界面钉在 "main" 上 30 秒。
func RepoDefaultBranch(ctx context.Context, client *http.Client, a API) string {
	if client == nil {
		client = nethealth.Client(30 * time.Second)
	}
	key := "defaultbranch|" + a.Base
	if e, ok := refsCached(key, time.Now()); ok && e.text != "" {
		return e.text
	}
	var info struct {
		DefaultBranch string `json:"default_branch"`
	}
	if err := fetchJSON(ctx, client, a.Base, &info); err != nil {
		return "main"
	}
	if b := strings.TrimSpace(info.DefaultBranch); b != "" {
		refsCachePut(key, refsCacheEntry{text: b})
		return b
	}
	return "main"
}

// ListReleaseRefs 返回发布通道的版本：标签 + 名字像 release/stable 的分支，按提交时间新→旧。
//
// 结果进 30 秒缓存：一次刷新里它会被要两遍（版本下拉 + 解析"跟随最新"），而每遍都要
// 真打接口（GitHub 方言下还要给每个标签补一次提交详情）。见 refsCacheTTL。
func ListReleaseRefs(ctx context.Context, client *http.Client, a API) ([]RefEntry, error) {
	if client == nil {
		client = nethealth.Client(60 * time.Second)
	}
	key := "release|" + a.Base
	if e, ok := refsCached(key, time.Now()); ok && e.entries != nil {
		return e.entries, nil
	}
	out, err := listReleaseRefsUncached(ctx, client, a)
	if err != nil {
		return nil, err
	}
	refsCachePut(key, refsCacheEntry{entries: out})
	return copyRefEntries(out), nil
}

// listReleaseRefsUncached 是 ListReleaseRefs 的真实取数（不打缓存）。
func listReleaseRefsUncached(ctx context.Context, client *http.Client, a API) ([]RefEntry, error) {
	out, err := listTags(ctx, client, a)
	if err != nil {
		return nil, err
	}
	// 有的仓库用分支发布（release/v1.2、stable…）：一并列出，但仍然按时间排序。
	branches, err := listReleaseBranches(ctx, client, a)
	if err == nil {
		out = append(out, branches...)
	}
	sortRefsNewestFirst(out)
	if len(out) > 0 {
		out[0].Latest = true
	}
	return out, nil
}

// releaseBranchPrefixes 是"看起来像发布分支"的前缀（小写比较）。
var releaseBranchPrefixes = []string{"release", "stable", "rel-"}

// isReleaseBranchName 判断分支名是否属于发布线。
func isReleaseBranchName(name string) bool {
	lower := strings.ToLower(strings.TrimSpace(name))
	for _, p := range releaseBranchPrefixes {
		if strings.HasPrefix(lower, p) {
			return true
		}
	}
	return false
}

// listReleaseBranches 找出发布线分支（没有就返回空）。
func listReleaseBranches(ctx context.Context, client *http.Client, a API) ([]RefEntry, error) {
	branches, err := listBranches(ctx, client, a)
	if err != nil {
		return nil, err
	}
	var out []RefEntry
	for _, b := range branches {
		if isReleaseBranchName(b.Name) {
			out = append(out, b)
		}
	}
	return out, nil
}

// listTags 列出标签（GitLab：commit 自带时间/标题；GitHub：只有 sha，需要补一次提交详情）。
func listTags(ctx context.Context, client *http.Client, a API) ([]RefEntry, error) {
	const perPage = 100
	var out []RefEntry
	if a.GitHub {
		var tags []struct {
			Name   string `json:"name"`
			Commit struct {
				SHA string `json:"sha"`
			} `json:"commit"`
		}
		u := fmt.Sprintf("%s/tags?per_page=%d", a.Base, perPage)
		if err := fetchJSON(ctx, client, u, &tags); err != nil {
			return nil, fmt.Errorf("获取发布版本清单失败：%w", err)
		}
		for _, t := range tags {
			out = append(out, makeRefEntry("tag", t.Name, t.Commit.SHA, "", "", "", ""))
		}
		enrichGitHubTagDates(ctx, client, a, out)
		return out, nil
	}

	for page := 1; page <= 10; page++ {
		u := fmt.Sprintf("%s/repository/tags?per_page=%d&page=%d", a.Base, perPage, page)
		var tags []struct {
			Name   string `json:"name"`
			Commit struct {
				ID            string `json:"id"`
				ShortID       string `json:"short_id"`
				Title         string `json:"title"`
				AuthorName    string `json:"author_name"`
				CreatedAt     string `json:"created_at"`
				CommittedDate string `json:"committed_date"`
			} `json:"commit"`
		}
		if err := fetchJSON(ctx, client, u, &tags); err != nil {
			return nil, fmt.Errorf("获取发布版本清单失败：%w", err)
		}
		for _, t := range tags {
			when := t.Commit.CommittedDate
			if when == "" {
				when = t.Commit.CreatedAt
			}
			e := makeRefEntry("tag", t.Name, t.Commit.ID, t.Commit.ShortID, t.Commit.Title, t.Commit.AuthorName, friendlyTime(when))
			e.sortKey = sortKeyOf(when)
			out = append(out, e)
		}
		if len(tags) < perPage {
			break
		}
	}
	return out, nil
}

// listBranches 列出分支（含提交时间，供排序与"最新"判断）。
func listBranches(ctx context.Context, client *http.Client, a API) ([]RefEntry, error) {
	const perPage = 100
	var out []RefEntry
	if a.GitHub {
		var branches []struct {
			Name   string `json:"name"`
			Commit struct {
				SHA string `json:"sha"`
			} `json:"commit"`
		}
		u := fmt.Sprintf("%s/branches?per_page=%d", a.Base, perPage)
		if err := fetchJSON(ctx, client, u, &branches); err != nil {
			return nil, err
		}
		for _, b := range branches {
			out = append(out, makeRefEntry("branch", b.Name, b.Commit.SHA, "", "", "", ""))
		}
		return out, nil
	}
	for page := 1; page <= 10; page++ {
		u := fmt.Sprintf("%s/repository/branches?per_page=%d&page=%d", a.Base, perPage, page)
		var branches []struct {
			Name   string `json:"name"`
			Commit struct {
				ID            string `json:"id"`
				ShortID       string `json:"short_id"`
				Title         string `json:"title"`
				AuthorName    string `json:"author_name"`
				CreatedAt     string `json:"created_at"`
				CommittedDate string `json:"committed_date"`
			} `json:"commit"`
		}
		if err := fetchJSON(ctx, client, u, &branches); err != nil {
			return nil, err
		}
		for _, b := range branches {
			when := b.Commit.CommittedDate
			if when == "" {
				when = b.Commit.CreatedAt
			}
			e := makeRefEntry("branch", b.Name, b.Commit.ID, b.Commit.ShortID, b.Commit.Title, b.Commit.AuthorName, friendlyTime(when))
			e.sortKey = sortKeyOf(when)
			out = append(out, e)
		}
		if len(branches) < perPage {
			break
		}
	}
	return out, nil
}

// ListDevCommits 返回开发通道的一页提交（新→旧）；hasMore 表示还有下一页。
//
// ref 传默认分支（main）；也可以传标签/提交，用于"看某个版本之后的提交"。
func ListDevCommits(ctx context.Context, client *http.Client, a API, ref string, page, perPage int) ([]RefEntry, bool, error) {
	if strings.TrimSpace(ref) == "" {
		ref = "main"
	}
	if page < 1 {
		page = 1
	}
	if perPage <= 0 || perPage > 100 {
		perPage = 50
	}
	if client == nil {
		client = nethealth.Client(60 * time.Second)
	}
	if a.GitHub {
		u := fmt.Sprintf("%s/commits?sha=%s&per_page=%d&page=%d", a.Base, url.QueryEscape(ref), perPage, page)
		var commits []struct {
			SHA    string `json:"sha"`
			Commit struct {
				Message string `json:"message"`
				Author  struct {
					Name string `json:"name"`
					Date string `json:"date"`
				} `json:"author"`
			} `json:"commit"`
		}
		if err := fetchJSON(ctx, client, u, &commits); err != nil {
			return nil, false, fmt.Errorf("获取提交记录失败：%w", err)
		}
		out := make([]RefEntry, 0, len(commits))
		for _, c := range commits {
			out = append(out, makeRefEntry("commit", "", c.SHA, "", firstLine(c.Commit.Message), c.Commit.Author.Name, friendlyTime(c.Commit.Author.Date)))
		}
		return out, len(commits) == perPage, nil
	}

	u := fmt.Sprintf("%s/repository/commits?ref_name=%s&per_page=%d&page=%d", a.Base, url.QueryEscape(ref), perPage, page)
	var commits []struct {
		ID         string `json:"id"`
		ShortID    string `json:"short_id"`
		Title      string `json:"title"`
		AuthorName string `json:"author_name"`
		CreatedAt  string `json:"created_at"`
	}
	if err := fetchJSON(ctx, client, u, &commits); err != nil {
		return nil, false, fmt.Errorf("获取提交记录失败：%w", err)
	}
	out := make([]RefEntry, 0, len(commits))
	for _, c := range commits {
		out = append(out, makeRefEntry("commit", "", c.ID, c.ShortID, c.Title, c.AuthorName, friendlyTime(c.CreatedAt)))
	}
	return out, len(commits) == perPage, nil
}

// Refs 是界面统一入口：按通道返回版本清单，并标出"最新"与"当前"。
func Refs(ctx context.Context, opt Options, channel string, page, perPage int) (RefsResult, error) {
	res := RefsResult{Channel: channel, Entries: []RefEntry{}}
	if !IsChannel(channel) {
		channel = ChannelDev
		res.Channel = channel
	}
	a, err := apiBase(opt.endpoint())
	if err != nil {
		return res, err
	}
	client := nethealth.Client(60 * time.Second)
	if channel == ChannelRelease {
		entries, err := ListReleaseRefs(ctx, client, a)
		if err != nil {
			return res, err
		}
		res.Entries = entries
	} else {
		res.DefaultBranch = RepoDefaultBranch(ctx, client, a)
		entries, hasMore, err := ListDevCommits(ctx, client, a, res.DefaultBranch, page, perPage)
		if err != nil {
			return res, err
		}
		// 开发通道的第一项代表"跟随默认分支最新"：切过去之后继续自动更新，
		// 而不是把目标钉死在这一笔提交上。
		if page == 1 && len(entries) > 0 {
			entries[0].Follow = true
		}
		res.Entries, res.HasMore = entries, hasMore
	}
	st, _ := LoadState(opt.Root)
	res.Baseline = strings.TrimSpace(st.BaselineSHA)
	res.FollowRef = strings.TrimSpace(st.Branch)
	if res.FollowRef == "" {
		res.FollowRef = opt.branch()
	}
	res.FollowLatest = true // 缺省：调用方（RPC）会用设置里的值覆盖
	markLatestAndCurrent(&res, page <= 1)
	return res, nil
}

// markLatestAndCurrent 标出"最新"与"当前"。
//
// firstPage 只在第 1 页为真：分页的第 2 页起，切片第 0 项只是"历史里的第一条"，不是最新
// （早期版本对它也打 Latest，界面就把一屏旧提交的第一条显示成【最新】，误导玩家）。
//
// "当前"优先认**本地实际同步到的提交**（基线），其次才认"跟随目标同名"：回退之后跟随目标仍是
// 分支（例如 main），但本地代码停在某个更旧的提交上，这时必须把那一项标成当前，否则界面会
// 假报"你在最新上"。
func markLatestAndCurrent(res *RefsResult, firstPage bool) {
	for i := range res.Entries {
		e := &res.Entries[i]
		if firstPage && i == 0 {
			e.Latest = true
		}
		if res.Baseline != "" && strings.EqualFold(e.SHA, res.Baseline) {
			e.Current = true
			// 本地所在的提交不是最新那一笔 → 只是"落后"，不是回退（见 BehindLatest 注释）
			if !e.Latest {
				res.BehindLatest = true
			}
			continue
		}
		if res.FollowRef != "" && strings.EqualFold(e.Name, res.FollowRef) {
			e.Current = true
		}
	}
	// "落后"必须以**本通道最新的提交**为准，不能只看当前这一页里有没有匹配项：
	// 基线可能不在这一页（Dev 的积压超过一页）或压根不是一个被列出的 ref（Release 通道下
	// 基线通常是 main 的某个提交，而列表里只有标签）。只看页内匹配会出现"本地落后很远，
	// 状态行却说『跟随最新（已最新）』"（审计复现）。
	if res.Baseline != "" && len(res.Entries) > 0 &&
		!strings.EqualFold(res.Entries[0].SHA, res.Baseline) {
		res.BehindLatest = true
	}
}

// LatestRef 解析"当前通道的最新"：
//
//	Dev     → 默认分支名（切过去之后**继续跟随**它自动更新）
//	Release → 最新的发布版本（第一个标签/发布分支名，切过去即钉在该发布版本上）
//
// 供界面上的「跟随最新」用：真正的最新由后端在**切换那一刻**解析，而不是拿界面几分钟前加载的
// 清单去猜 —— 否则刚推上去的新提交要等下次刷新清单才能被切到。
func LatestRef(ctx context.Context, opt Options, channel string) (ref, label string, err error) {
	if !IsChannel(channel) {
		channel = ChannelDev
	}
	a, err := apiBase(opt.endpoint())
	if err != nil {
		return "", "", err
	}
	client := nethealth.Client(60 * time.Second)
	if channel == ChannelRelease {
		entries, err := ListReleaseRefs(ctx, client, a)
		if err != nil {
			return "", "", err
		}
		if len(entries) == 0 {
			return "", "", fmt.Errorf("上游还没有任何发布版本（标签 / release 分支）")
		}
		top := entries[0]
		name := top.Name
		if name == "" {
			name = top.SHA // 极端情况：条目没有名字（纯提交），退回 SHA
		}
		kind := "最新发布版本"
		if top.Kind == "branch" {
			kind = "最新发布分支"
		}
		return name, fmt.Sprintf("%s（%s %s）", name, kind, top.Short), nil
	}
	branch := RepoDefaultBranch(ctx, client, a)
	return branch, fmt.Sprintf("%s（默认分支最新提交）", branch), nil
}

// sortRefsNewestFirst 按提交时间从新到旧排序；时间缺失的排在最后（保持原顺序）。
func sortRefsNewestFirst(entries []RefEntry) {
	sort.SliceStable(entries, func(i, j int) bool {
		ti, tj := entries[i].sortKey, entries[j].sortKey
		switch {
		case ti.IsZero() && tj.IsZero():
			return false
		case ti.IsZero():
			return false
		case tj.IsZero():
			return true
		default:
			return ti.After(tj)
		}
	})
}

// sortKeyOf 把上游给的时间字符串解析成时间戳（解析不了返回零值）。
func sortKeyOf(s string) time.Time {
	s = strings.TrimSpace(s)
	if s == "" {
		return time.Time{}
	}
	for _, layout := range []string{time.RFC3339, "2006-01-02T15:04:05.000-07:00", "2006-01-02T15:04:05.000Z07:00"} {
		if t, err := time.Parse(layout, s); err == nil {
			return t
		}
	}
	return time.Time{}
}

// enrichWorkers 是"标签时间补齐"的并发数。
//
// 独立成变量是为了能在测试里钉住"在途请求数有上限"这件事；同时它永远受 fetchJSON 的
// 站点闸门（apiMaxInFlight）二次约束 —— 两层都在，最坏情况不会随调用点增加而变差。
var enrichWorkers = 4

// enrichGitHubTagDates 给 GitHub 的标签补上提交时间（/tags 接口不带时间）。
//
// 只补前 30 个（界面一页够用），并行 4 路；失败就留空，不影响列表本身。
//
// 这是**装饰性**请求（只为让"从新到旧"的排序有真实时间依据）：配额已知用尽时直接跳过
// —— 30 次调用打过去只会拿到 30 个 403，列表本身照样能用（顺序退化成接口给的顺序）。
// 关键请求（标签/分支列表本身）不走这条捷径，宁可拿到上游的 403 也不靠本地推算猜。
func enrichGitHubTagDates(ctx context.Context, client *http.Client, a API, entries []RefEntry) {
	limit := len(entries)
	if limit > 30 {
		limit = 30
	}
	if limit == 0 || quotaExhaustedNow(a.Base) {
		return
	}
	var (
		wg  sync.WaitGroup
		sem = make(chan struct{}, enrichWorkers)
	)
	for i := 0; i < limit; i++ {
		if entries[i].SHA == "" {
			continue
		}
		wg.Add(1)
		sem <- struct{}{}
		go func(i int) {
			defer wg.Done()
			defer func() { <-sem }()
			var c struct {
				SHA    string `json:"sha"`
				Commit struct {
					Message string `json:"message"`
					Author  struct {
						Name string `json:"name"`
						Date string `json:"date"`
					} `json:"author"`
				} `json:"commit"`
			}
			u := fmt.Sprintf("%s/commits/%s", a.Base, entries[i].SHA)
			if err := fetchJSON(ctx, client, u, &c); err != nil {
				return
			}
			entries[i].Title = firstLine(c.Commit.Message)
			entries[i].Author = c.Commit.Author.Name
			entries[i].When = friendlyTime(c.Commit.Author.Date)
			entries[i].sortKey = sortKeyOf(c.Commit.Author.Date)
		}(i)
	}
	wg.Wait()
}

// firstLine 取提交信息的第一行（GitHub 的 message 可能带正文）。
func firstLine(s string) string {
	if i := strings.IndexAny(s, "\r\n"); i >= 0 {
		return strings.TrimSpace(s[:i])
	}
	return strings.TrimSpace(s)
}
