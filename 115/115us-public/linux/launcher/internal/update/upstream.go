package update

import (
	"bytes"
	"context"
	"crypto/sha1"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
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

	"dfolauncher/internal/nethealth"
)

// 本文件解决一个会把玩家"卡死"的问题（2026-09-21 玩家实测）。
//
// 变更文件清单原来只来自 GitLab 的 /repository/compare 的 diffs，而那个数组**有数量上限**
// （实测一次 130 个文件的变更只返回前 100 条），超出的部分被静默丢弃。于是：
//
//	internal/character/learning.go  排在前 100 条 → 被更新成新版（initialSkills 返回 1 个值）
//	internal/character/detail.go    排在其后     → 没被更新，仍是旧版（返回 2 个值）
//
// 两个文件对不上，go build 直接失败；更要命的是**基线照样推进**，以后再也不会重新下载它们，
// 玩家就会永远停在"编译失败"上。
//
// 改用 /repository/tree（GitLab）/ git/trees（GitHub）：它没有这个上限（GitLab 100/页分页、
// GitHub 一次全量），而且每个条目带 blob id，可以和本地内容算出的 git blob SHA 直接比对 ——
// 不需要下载任何文件内容就能查出"哪些文件与上游不一致"。
//
// 2026-09-25 起比对范围从 `.go` 扩大到**全部文本类文件**（见 textExts）：玩家实测一次
// 227~383 个文件的更新里，configs/dungeons.training-room.json 排在 compare diffs 的
// 第 203 位（上限 100 条）被静默丢弃，而引用它的 .go 全部更新到位 —— 新 gateway 启动
// 即 Fatal（open ...dungeons.training-room.json: The system cannot find the file specified）。
// 文本类文件体积小（最大的也就几 MB），全部纳入 tree 比对成本可忽略；二进制大文件
// （configs/equipment-full.data 实测 326MB）不读内容，只在对账时查存在性（见 ReconcileTree）。
//
// 分工：文本类走 tree 比对（数量多、文件小，读一遍很快）；其余文件仍用 compare 的 diffs。
// 删除动作只信 compare（tree 无法区分"上游删除了它"和"这是玩家自己加的文件"）。
//
// 参与内容比对的**只有** textExts 里的文本类文件。二进制大文件按用户决策（2026-10-04）
// 一律不做内容比对、也不比大小：服务端程序（.exe）、客户端归档（.pvf）与大数据配置
// （.data，实测 configs/equipment-full.data 326MB）读一遍的成本远超收益 —— 它们的正确性
// 由"上游有就必须存在"的存在性检查（ReconcileTree）与整体下载（不做逐字节复核）保证。

// blobSHA 计算 git 的 blob 哈希：sha1("blob <长度>\0" + 内容)。GitLab tree 的 id 就是这个值。
func blobSHA(content []byte) string {
	h := sha1.New()
	fmt.Fprintf(h, "blob %d\x00", len(content))
	h.Write(content)
	return hex.EncodeToString(h.Sum(nil))
}

// blobSHAs 一次给出"原样"与"LF 规范化后"两个 blob SHA（比对时命中任一即视为一致）。
//
// 为什么要专门写这个：仓库里的源码是 LF，而 Windows 上的工具（编辑器、解压器）会把玩家本地
// 文件改成 CRLF —— 原样哈希必然不同，会误报"文件被改过"。但早先的写法对**每个文件**都算两遍
// SHA-1，而且用 string(b) 做整文件拷贝来找 CRLF（CRLF 文件还要再拷两次），在 2000+ 个文本
// 文件、30MB 规模的 server/ 子树上纯属白烧 CPU 与内存。
//
// 现在的做法：bytes.Contains 直接扫字节（不拷贝）；没有 CRLF 时**只算一次**，两个值相同。
func blobSHAs(content []byte) [2]string {
	raw := blobSHA(content)
	if !bytes.Contains(content, crlf) {
		return [2]string{raw, raw}
	}
	return [2]string{raw, blobSHA(normalizeLF(content))}
}

// crlf 是 CRLF 探测用的字节串（避免每次调用都分配）。
var crlf = []byte("\r\n")

// normalizeLF 把 CRLF 换成 LF。只对文本类文件调用（isTextPath），二进制内容不做任何变换。
func normalizeLF(b []byte) []byte {
	if !bytes.Contains(b, crlf) {
		return b
	}
	return []byte(strings.ReplaceAll(string(b), "\r\n", "\n"))
}

// ErrTreeTruncated 表示上游文件清单**不完整**：GitHub 的 git/trees 在大仓库上会返回
// truncated=true（一个响应放不下整棵树，官方上限约 10 万条目 / 7MB），此时拿到的清单是
// 残缺的 —— 既不能用来做内容比对，更不能用来支撑"上游没有 = 本地多余"的结论（会误删
// 玩家的文件）。各调用方的处理约定：
//
//   - 内容比对（DiffTextFiles）：降级为"无文本清单"，本次更新退回 compare 的 diffs，
//     并由 CheckResult.TreeDegraded 如实标记（界面/日志据此提示清单可能不完整）；
//   - 全量对账（ReconcileTree，在 Apply 尾部）：跳过对账、保留已应用的主清单并打警告 ——
//     不能因为"没法复核"就把一次已经成功的更新整体回滚掉；
//   - 残留源文件对账（sourcecheck.FindExtra）：**必须**按错误上报并中止，它的结论是
//     "这些文件可以删"，清单不完整时给出的结论会误删玩家正常的源文件。
var ErrTreeTruncated = errors.New("上游文件清单被截断（不完整）")

// treePageWorkers 是并发拉取上游文件清单分页的并发数。
//
// 为什么必须并发：GitLab 的 tree 端点每页上限 100 条，本仓库 server/ 子树实测 2308 条 =
// 24 页，而这是**海外直连**（每页 RTT 实测 0.7s）—— 串行翻页光清单就要 16 秒，一次更新里
// 还要被 Check / Apply / 对账各拉一遍。改成并发后同一批 24 页实测 3.4 秒（4.7 倍）。
//
// 取 8 的理由：gitgud.io 未登录 API 有限流（响应头 throttle_unauthenticated_api），
// 实测 8 路并发拉满 24 页全部 200、没有触发 429；同时受限于"任一页失败即整体报错"的
// 完整性契约，并发也不能靠重试掩盖失败。
//
// ⚠ 2026-10-05 起这不是**实际**并发度：每一页的请求都要先过"站点在途闸门"
//（apiGateFor / apiMaxInFlight，见 httpfail.go），实际并发是 min(本值, apiMaxInFlight)。
// 调大本值不会提高并发，只会让排队的人更多 —— 要改并发请改 apiMaxInFlight。
var treePageWorkers = 8

// treeCache 按 (API, scope, ref) 缓存上游文件清单。
//
// 只缓存**不可变的 ref**（提交 SHA，见 cacheableRef）：一次更新里同一份清单会被要三次
// （Check 出清单、Apply 前重查、Apply 尾部对账），而清单拉一遍要几秒。ref 是提交 SHA 时，
// "同一 ref 的清单"是永久有效的，缓存绝对安全；分支名会移动，所以分支名不缓存。
var treeCache = struct {
	sync.Mutex
	m map[string]map[string]string
}{m: map[string]map[string]string{}}

// treeCacheMaxEntries 是缓存条数上限：一条 ≈ 全部路径 + blob SHA（2300 条约 0.3MB），
// 正常一次会话只会有 1~2 条（Check 的 SHA、对账的 SHA）。超出就整体丢弃，不做 LRU。
const treeCacheMaxEntries = 8

// cacheableRef 判断 ref 是否是不可变的提交 SHA（40 位 SHA-1 或 64 位 SHA-256 的十六进制）。
func cacheableRef(ref string) bool {
	if len(ref) != 40 && len(ref) != 64 {
		return false
	}
	for _, r := range ref {
		switch {
		case r >= '0' && r <= '9', r >= 'a' && r <= 'f', r >= 'A' && r <= 'F':
		default:
			return false
		}
	}
	return true
}

// treeCacheKey 生成缓存键。
func treeCacheKey(a API, scope, ref string) string {
	return a.Base + "|" + scope + "|" + strings.ToLower(ref)
}

// treeCacheGet / treeCachePut 读写清单缓存（命中返回副本，避免调用方改到缓存）。
func treeCacheGet(key string) (map[string]string, bool) {
	treeCache.Lock()
	defer treeCache.Unlock()
	got, ok := treeCache.m[key]
	if !ok {
		return nil, false
	}
	out := make(map[string]string, len(got))
	for k, v := range got {
		out[k] = v
	}
	return out, true
}

func treeCachePut(key string, entries map[string]string) {
	// 存副本：返回给调用方的就是同一个 map，缓存不该和调用方共享可变状态。
	cp := make(map[string]string, len(entries))
	for k, v := range entries {
		cp[k] = v
	}
	treeCache.Lock()
	defer treeCache.Unlock()
	if len(treeCache.m) >= treeCacheMaxEntries {
		treeCache.m = map[string]map[string]string{}
	}
	treeCache.m[key] = cp
}

// fetchTreePage 取 GitLab tree 的一页。
//
// 返回三个值：blob（路径 → blob SHA）、entries（**该页原始条目数**，含目录条目）、
// totalPages（响应头 x-total-pages，未知为 0）。
//
// 为什么必须把 entries 单独带出来：GitLab 的 tree 端点把**目录**也当条目返回
// （server/reference、server/analysis-tools…），一页 100 条里可能一条 blob 都没有。
// 判断"这是不是最后一页"只能看原始条目数，用 blob 数会把满页误判成末页、
// 直接漏掉后面 20 多页（2026-10-04 实测踩过：清单变空 → 更新功能静默失效）。
func fetchTreePage(ctx context.Context, client *http.Client, a API, scope, ref string, page, perPage int) (map[string]string, int, int, error) {
	u := fmt.Sprintf("%s/repository/tree?path=%s&recursive=true&per_page=%d&page=%d&ref=%s",
		a.Base, url.QueryEscape(scope), perPage, page, url.QueryEscape(ref))
	// 与 fetchJSON 同一套：逐次放宽的重试，且每一趟各自取一次在途名额（见 fetchOnce）。
	//
	// 原来这里只有一次 client.Do：清单分页是启动器最大的并发源（treePageWorkers 8 > 闸门 4），
	// 也正是实网实测里真正会挂死的那一步（83 秒 Client.Timeout while reading body）。只让
	// 元数据接口享受重试、把最容易卡的一步留在一次性请求上，等于给整次检查留了一个必死位。
	body, hdr, err := getJSONAs(ctx, client, u, 8<<20, notFoundTree)
	if err != nil {
		if errors.Is(err, errNoResourceTree) {
			// 这句 404 已经把方向指清了（分支名写错 / 该源没发布这份清单），不再套前缀。
			return nil, 0, 0, err
		}
		return nil, 0, 0, fmt.Errorf("获取上游文件清单失败：%w", err)
	}
	totalPages := 0
	if v := strings.TrimSpace(hdr.Get("X-Total-Pages")); v != "" {
		totalPages, _ = strconv.Atoi(v)
	}
	var entries []struct {
		Path string `json:"path"`
		Type string `json:"type"`
		ID   string `json:"id"`
	}
	if err := json.Unmarshal(body, &entries); err != nil {
		return nil, 0, 0, fmt.Errorf("上游文件清单格式错误：%w", err)
	}
	out := make(map[string]string, len(entries))
	for _, e := range entries {
		if e.Type == "blob" && e.Path != "" && e.ID != "" {
			out[e.Path] = e.ID
		}
	}
	return out, len(entries), totalPages, nil
}

// UpstreamTree 拉取上游 scope 下所有 blob 的路径 → blob SHA。
//
// GitLab：/repository/tree 按 scope 分页取全（100/页；先取第 1 页并从 x-total-pages 得知
// 总页数，其余页**并发**取，实测 24 页从 16s 降到 3.4s。任缺一页即整体报错 —— 上游清单必须
// 完整，sourcecheck 会拿它做"上游没有 = 本地多余"的判断）；
// GitHub：git/trees 一次返回全树，scope 过滤在本地做（git/trees 的 recursive=1 是全量，
// 响应带 truncated 标志 —— 命中时返回 ErrTreeTruncated，见其文档）。
//
// ref 既可以是分支名也可以是提交 SHA：传 SHA 时会走进程内清单缓存（同一份清单在一次更新里
// 会被要三次），传分支名则每次都真联网（分支会移动，缓存它会拿到过期清单）。
func UpstreamTree(ctx context.Context, client *http.Client, a API, branch, scope string) (map[string]string, error) {
	if strings.TrimSpace(branch) == "" {
		branch = "main"
	}
	if client == nil {
		client = nethealth.Client(60 * time.Second)
	}
	key := ""
	if cacheableRef(branch) {
		key = treeCacheKey(a, scope, branch)
		if hit, ok := treeCacheGet(key); ok {
			return hit, nil
		}
	}
	if a.GitHub {
		u := a.treeURL(branch, scope, 0)
		var tree struct {
			Entries []struct {
				Path string `json:"path"`
				Type string `json:"type"`
				SHA  string `json:"sha"`
			} `json:"tree"`
			Truncated bool `json:"truncated"`
		}
		if err := fetchJSON(ctx, client, u, &tree); err != nil {
			return nil, err
		}
		if tree.Truncated {
			return nil, fmt.Errorf("%w：GitHub 的 git/trees 返回 truncated=true", ErrTreeTruncated)
		}
		out := map[string]string{}
		prefix := strings.TrimSuffix(scope, "/")
		for _, e := range tree.Entries {
			if e.Type != "blob" || e.Path == "" || e.SHA == "" {
				continue
			}
			if scope != "" && e.Path != prefix && !strings.HasPrefix(e.Path, prefix+"/") {
				continue
			}
			out[e.Path] = e.SHA
		}
		if key != "" {
			treeCachePut(key, out)
		}
		return out, nil
	}

	const perPage = 100
	if err := ctx.Err(); err != nil {
		return nil, err
	}
	// 第 1 页兼作"探页数"：拿到 x-total-pages 就能一次性并发拉完其余页。
	first, entries, totalPages, err := fetchTreePage(ctx, client, a, scope, branch, 1, perPage)
	if err != nil {
		return nil, err
	}
	out := make(map[string]string, len(first))
	for k, v := range first {
		out[k] = v
	}
	if entries < perPage {
		if key != "" {
			treeCachePut(key, out)
		}
		return out, nil // 只有一页
	}
	if totalPages > 100 { // 100 页 × 100 = 10000 个文件，足够；再多说明范围选错了
		return nil, fmt.Errorf("上游文件清单分页过多（%d 页），已放弃对账", totalPages)
	}
	if totalPages <= 1 {
		// 上游没给 x-total-pages（老版本 GitLab / 其它 GitLab 方言）：退回串行翻页，
		// 边拉边判断"这页是否满"，语义与并发路径一致。
		return fetchTreePagesSerial(ctx, client, a, scope, branch, out, perPage, key)
	}

	// 并发拉第 2..N 页。任一页失败即取消其余任务并整体报错：清单不完整时的结论
	// （"这些文件上游没有"）会误删玩家文件，宁可让调用方拿到错误。
	ctx, cancel := context.WithCancel(ctx)
	defer cancel()
	var (
		mu       sync.Mutex
		wg       sync.WaitGroup
		firstErr error
	)
	jobs := make(chan int)
	for i := 0; i < treePageWorkers; i++ {
		wg.Add(1)
		go func() {
			defer wg.Done()
			for page := range jobs {
				got, _, _, err := fetchTreePage(ctx, client, a, scope, branch, page, perPage)
				mu.Lock()
				if err != nil {
					if firstErr == nil {
						firstErr = err
						cancel()
					}
					mu.Unlock()
					return
				}
				for k, v := range got {
					out[k] = v
				}
				mu.Unlock()
			}
		}()
	}
	for page := 2; page <= totalPages; page++ {
		select {
		case jobs <- page:
		case <-ctx.Done():
			close(jobs)
			wg.Wait()
			return nil, firstErr
		}
	}
	close(jobs)
	wg.Wait()
	if firstErr != nil {
		return nil, firstErr
	}
	if key != "" {
		treeCachePut(key, out)
	}
	return out, nil
}

// fetchTreePagesSerial 是没有 x-total-pages 时的串行翻页（从第 2 页开始，out 已含第 1 页）。
func fetchTreePagesSerial(ctx context.Context, client *http.Client, a API, scope, ref string,
	out map[string]string, perPage int, cacheKey string) (map[string]string, error) {
	for page := 2; page <= 100; page++ {
		got, entries, _, err := fetchTreePage(ctx, client, a, scope, ref, page, perPage)
		if err != nil {
			return nil, err
		}
		for k, v := range got {
			out[k] = v
		}
		if entries < perPage { // 末页：按**原始条目数**判断（目录条目也算，见 fetchTreePage）
			if cacheKey != "" {
				treeCachePut(cacheKey, out)
			}
			return out, nil
		}
	}
	return nil, fmt.Errorf("上游文件清单分页过多（超过 100 页），已放弃对账")
}

// LocalTextBlobs 计算本地 scope 下所有文本类文件的 blob SHA（键为相对 root 的斜杠路径）。
//
// 同时给出"原样"和"LF 规范化后"两个值：前者匹配仓库里原本就是 CRLF 的文件，后者匹配
// 被 Windows 工具改成 CRLF 的文本文件。命中任一即视为一致。二进制文件不进结果。
func LocalTextBlobs(root, scope string) (map[string][2]string, error) {
	base := filepath.Join(root, filepath.FromSlash(scope))
	out := map[string][2]string{}
	err := filepath.WalkDir(base, func(p string, d os.DirEntry, err error) error {
		if err != nil {
			if os.IsNotExist(err) {
				return nil
			}
			return err
		}
		if d.IsDir() {
			for _, skip := range walkSkipDirs {
				if d.Name() == skip {
					return filepath.SkipDir // 任意层级：启动器的缓存/备份目录
				}
			}
			for _, skip := range localSkipDirs {
				if d.Name() == skip && filepath.Dir(p) == base {
					return filepath.SkipDir
				}
			}
			return nil
		}
		rel, err := filepath.Rel(root, p)
		if err != nil {
			return err
		}
		if !isTextPath(rel) {
			return nil
		}
		data, err := os.ReadFile(p)
		if err != nil {
			return nil // 读不到就当不需要更新，不阻塞
		}
		out[filepath.ToSlash(rel)] = blobSHAs(data)
		return nil
	})
	if err != nil {
		return nil, err
	}
	return out, nil
}

// textExts 是参与 tree 内容比对的"文本类"扩展名（小写、含点）。
//
// 为什么不再只比 .go：9/21 那次 compare 截断把两个 .go 对不上、编译失败，当时给 .go 加了
// tree 兜底；2026-09-25 同型问题在 .json 上重演（训练房配置被截断丢弃，见文件头）。
// 与其等第三种扩展名出事，不如把文本类一次覆盖全 —— 服务端启动时硬性引用的配置
//（configs/*.json）全在这个集合里。二进制（.exe/.bin/.data/.pvf 等）不进集合：
// 大文件读一遍成本高，且"缺失"由对账的存在性检查兜住（ReconcileTree）。
var textExts = map[string]bool{
	".go": true, ".mod": true, ".sum": true,
	".json": true, ".md": true, ".txt": true, ".py": true,
	".yml": true, ".yaml": true, ".xml": true, ".ini": true, ".conf": true, ".cfg": true,
	".sql": true, ".proto": true, ".lua": true, ".toml": true,
	".bat": true, ".cmd": true, ".ps1": true, ".sh": true,
	".html": true, ".css": true, ".js": true, ".ts": true, ".csv": true, ".tsv": true,
}

// isTextPath 判断路径是否为参与 tree 比对的文本类文件。
func isTextPath(p string) bool {
	return textExts[strings.ToLower(path.Ext(p))]
}

// localMaintained 是"本地维护的运行时文件"：上游可能跟踪了模板，但玩家本地那份由启动器写过
//（存档路径），内容与模板必然不同。内容比对会把它们判成"不一致"，于是一次普通更新就会拿模板
// 覆盖玩家真实配置、直接打坏环境 —— 这些路径永不参与 tree 清单与对账。上游真要发新版模板，
// 应该走别的安装路径，而不是悄悄覆盖运行时文件。launcher.local.json 上游已停止跟踪
//（.gitignore），这里属于防御：万一哪天又被提交回来，也不能拿仓库模板盖掉玩家配置。
//
// ⚠ 与下面 localOnlyPrefixes 的分工：这两条运行数据文件已经被那条**前缀判据**整段挡下，
// 这里再点一次名属于双保险 —— 以后谁收窄前缀判据，存档库与它的配置仍有自己的名字挡着。
// 而 server/launcher.local.json 不在 runtime/ 下，只有点名这一层能保住它。
// （旧版本在这里断言"localOnlyDir 只跳过 server/ 下一级的 bin/ 与 runtime/，运行目录嵌套
// 两层不在覆盖范围内"——那是加前缀判据之前的事实，现在已不成立。）
//
// 历史：这里列过 server/work/dfo-lan/runtime/storage/pgdata/postgresql.conf —— 那条随业主
// 2026-10-05「彻底移除 pgsql 支持」换成下面这份 SQLite 存档配置。
var localMaintained = map[string]bool{
	// 玩家本机配置：旧启动器配置 + 存档配置（sqlite_path 写在它里面）。
	"server/launcher.local.json":                     true,
	"server/work/dfo-lan/runtime/storage/local.json": true,
	// 存档本体：任何情况下都不许删、也不许被上游内容覆盖。
	"server/work/dfo-lan/runtime/storage/dfolan.sqlite3": true,
}

// localSkipDirs 是本地会有、上游不会有（被 .gitignore 排除）的目录。
var localSkipDirs = []string{"bin", "runtime"}

// walkSkipDirs 是本地遍历时**任意层级**都要跳过的目录名：启动器的下载缓存与更新备份
// 里存的是上游文件的副本（路径结构与仓库一致），不跳过的话它们会被当成"本地文件"
// 参与比对 —— 白读几百个文件是小事，跟上游 tree 对不上时还会干扰判断。
var walkSkipDirs = []string{"update-cache", "update-backup"}

// localOnlyPrefixes 是**任意深度**都算本地专有的目录前缀。整合包的运行数据不在 server/
// 的第一层，而在 server/work/dfo-lan/runtime/ 下（存档库 dfolan.sqlite3 与它的配置、
// 每次启动新建的 roles_persist_* 日志、被体检移出的 disabled-configs、以及 update-backup
// 里的更新副本），而 localSkipDirs 的判据只看 server/ 之后那一段，够不到这一层。
//
// 这条判据来自一次真实的数据破坏：上游删掉某个运行时段落的模板时，compare 会回一条
// deleted_file，而"本地维护件"的名单当时只挡 tree 写通道 —— 于是玩家本机那个同名文件
// 被一起删掉（PostgreSQL 配置，数据库随即起不来）。整段排除后不再依赖逐个点名；上游真要
// 往这里发文件也不会被静默丢掉：它会计入界面上的"不在更新范围"条数。
var localOnlyPrefixes = []string{"server/work/dfo-lan/runtime/"}

// localOnlyDir 判断路径是否落在本地专有目录下（server/bin、server/runtime，以及任意深度的
// server/work/dfo-lan/runtime）：这些目录上游不会有，
// 而本地放的是编译产物和运行数据（bin/wireprobe-pvf.exe、bin/wireprobe-handoff-source.exe、
// runtime/ 里的存档与数据库），任何情况下都不能拿上游的东西覆盖它们。
//
// 推论：PVF 直读默认程序 bin/wireprobe-pvf.exe **不可能**通过更新通道下发（它在 bin/ 下），
// 只能由本机编译产生 —— 这正是 serverbuild 要负责补齐它的原因（见 syncPVFDefault）。
func localOnlyDir(rel string) bool {
	for _, pre := range localOnlyPrefixes {
		if strings.HasPrefix(rel, pre) {
			return true
		}
	}
	rest := strings.TrimPrefix(rel, "server/")
	for _, d := range localSkipDirs {
		if rest == d || strings.HasPrefix(rest, d+"/") {
			return true
		}
	}
	return false
}

// DiffTextFiles 用上游 tree 比对本地文本类文件，返回需要新增/更新的文件。
//
// 只信"上游有"的结论：上游没有而本地有的文件**不在这里删** —— tree 分不清"上游删除了它"
// 和"这是玩家自己新建的文件"，删除动作交给 compare 的 deleted_file（见 Check）。
//
// 第二个返回值 degraded=true 表示上游清单被截断（ErrTreeTruncated）、本次**没有**拿到文本
// 清单：调用方应退回 compare 的 diffs 并如实提示"清单可能不完整"，而不是当成"没有差异"。
func DiffTextFiles(ctx context.Context, client *http.Client, a API, branch, root string) ([]FileChange, bool, error) {
	up, err := UpstreamTree(ctx, client, a, branch, "server")
	if err != nil {
		if errors.Is(err, ErrTreeTruncated) {
			return nil, true, nil
		}
		return nil, false, err
	}
	loc, err := LocalTextBlobs(root, "server")
	if err != nil {
		return nil, false, err
	}
	var out []FileChange
	for p, want := range up {
		if !isTextPath(p) || !isServerPath(p) || localOnlyDir(p) || localMaintained[p] {
			continue
		}
		cur, ok := loc[p]
		if !ok {
			out = append(out, FileChange{Path: p, Action: ActionAdd})
			continue
		}
		if cur[0] != want && cur[1] != want {
			out = append(out, FileChange{Path: p, Action: ActionUpdate})
		}
	}
	return out, false, nil
}

// DivergedTextFiles 返回"上游有、本地也有、但内容不一致"的文本类文件。
//
// 用来诊断"编译失败/启动失败但本地看着没缺文件"的情形：玩家的某个文件停在旧版本
// （例如上游改了函数签名或新增了配置引用，而这个文件因为变更清单被截断而没更新），
// 与其余文件对不上。
//
// 清单被截断（ErrTreeTruncated）时按错误上报：这是一份诊断结论，"查不出来"和
// "没有问题"必须区分开。
func DivergedTextFiles(ctx context.Context, client *http.Client, a API, branch, root string) ([]string, error) {
	up, err := UpstreamTree(ctx, client, a, branch, "server")
	if err != nil {
		return nil, err
	}
	loc, err := LocalTextBlobs(root, "server")
	if err != nil {
		return nil, err
	}
	var out []string
	for p, want := range up {
		if !isTextPath(p) || !isServerPath(p) || localOnlyDir(p) || localMaintained[p] {
			continue
		}
		cur, ok := loc[p]
		if !ok {
			continue // 本地缺失：那是"没下到"，另有分支处理
		}
		if cur[0] != want && cur[1] != want {
			out = append(out, p)
		}
	}
	return out, nil
}

// ReconcileTree 用上游 tree 对本地 server/ 全量对账（Apply 成功后的兜底自愈）。
//
// compare 的 diffs 有 100 条上限、超出被静默丢弃（2026-09-25 玩家实测：训练房配置排
// 第 203 位被丢，代码到了数据没到，gateway 启动即崩）。清单阶段（DiffTextFiles）已不
// 依赖 compare，这里是第二道保险：哪怕清单逻辑再出盲区，应用完成后也能就地发现——
//   - 文本类文件：比对 blob SHA，缺失或内容不一致都返回；
//   - 其它文件（可能数百 MB）：只查存在性（os.Stat），缺失才返回。
//
// 返回按路径排序的待写入清单；下载写入由调用方完成（有备份、可回滚）。
//
// 清单被截断（ErrTreeTruncated）时原样上报该错误：调用方（Apply 尾部）据此跳过本次对账
// 并打警告，但**不回滚**已经应用成功的主清单 —— 详见 ErrTreeTruncated 的文档。
func ReconcileTree(ctx context.Context, client *http.Client, a API, branch, root string) ([]FileChange, error) {
	up, err := UpstreamTree(ctx, client, a, branch, "server")
	if err != nil {
		return nil, err
	}
	var out []FileChange
	for p, want := range up {
		if !isServerPath(p) || localOnlyDir(p) || localMaintained[p] {
			continue
		}
		full := filepath.Join(root, filepath.FromSlash(p))
		st, err := os.Stat(full)
		if err != nil {
			if os.IsNotExist(err) {
				out = append(out, FileChange{Path: p, Action: ActionAdd})
				continue
			}
			return nil, err
		}
		if st.IsDir() || !isTextPath(p) {
			continue // 二进制只查存在性：内容对账成本高，且不会"被引用而缺失"
		}
		data, err := os.ReadFile(full)
		if err != nil {
			return nil, err
		}
		sums := blobSHAs(data)
		if sums[0] != want && sums[1] != want {
			out = append(out, FileChange{Path: p, Action: ActionUpdate})
		}
	}
	sort.Slice(out, func(i, j int) bool { return out[i].Path < out[j].Path })
	return out, nil
}

// MergeChanges 把 tree 比对结果与 compare 的结果合并成最终清单。
//
// tree 覆盖文本类文件（它没有数量上限，用来兜住"compare 截断漏文件"；读一遍也很便宜），
// 其余文件（configs/ 里的二进制等）仍以 compare 的 diffs 为准。
// 同一路径 tree 的判断优先（它看的是本地实际内容）；compare 的删除动作最强，覆盖一切。
func MergeChanges(fromTree, fromCompare []FileChange) []FileChange {
	idx := map[string]int{}
	var out []FileChange
	add := func(c FileChange) {
		p := path.Clean(filepath.ToSlash(c.Path))
		if p == "." || p == "" {
			return
		}
		i, ok := idx[p]
		if !ok {
			idx[p] = len(out)
			out = append(out, FileChange{Path: p, Action: c.Action})
			return
		}
		if c.Action == ActionDelete {
			out[i].Action = ActionDelete // 删除是更强的信息
		}
	}
	for _, c := range fromTree {
		add(c)
	}
	for _, c := range fromCompare {
		add(c)
	}
	return out
}
