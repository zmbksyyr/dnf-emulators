package config

import (
	"fmt"
	"net/url"
	"path/filepath"
	"strings"
)

// 缺省值。注意：不 import selfupdate/update——config 被它们间接依赖，避免循环。
// 两个包的 Default* 常量与此保持一致，另有防漂移测试。
//
// —— 业主 2026-10-07 定稿：**两端各只有一个源**，没有备用源、没有源切换 ——
//
//	服务端（整合包/tools 包、预编译产物、服务端源码跟随）：gitgud.io/fuckworld/115 @ main
//	启动器自更新（version.json + 启动器 exe）：           gitgud.io/yh9/115us-dfolauncher @ master
//
// 这两项就是全部内置源。第三方镜像与"备用源"条目已按要求**整体删除**；主源失败时如实报错
// （保留重试与提示），绝不静默改用别的源。玩家仍可手工编辑 launcher.settings.json 的
// update.endpoint / selfupdate.endpoint 做自定义（见 UpdateSource / SelfUpdateSource）。
const (
	// 启动器自身更新源（独立发布仓库，v1.2 自更新）—— 唯一源。
	defaultSelfUpdateEndpoint = "https://gitgud.io/yh9/115us-dfolauncher"
	defaultSelfUpdateBranch   = "master"

	// 服务端"跟随更新"源（上游源码仓库 + 发布仓库侧的 tools/manifest.json 与预编译包）——
	// 唯一源。2026-10-07 前缺省是 GitHub 镜像，业主已要求删除其它源、默认就是这一项。
	defaultUpdateEndpoint = "https://gitgud.io/fuckworld/115"
	defaultUpdateBranch   = "main"
)

// retiredUpdateEndpoints 是历年被当过结果/镜像用的服务端侧源地址，如今已被业主要求删除。
//
// 只做两件事，都是为了"其他源删除、默认为主源"在**存量设置文件**上也成立：
//   - 读设置时把它们当成当前缺省（retiredEndpoint，写盘失败时也不至于继续跟着老源走）；
//   - 启动时由 MigrateLegacySources 把设置文件里**恰好等于**这些值的项改写成当前缺省，
//     并删掉两个段里已不再被任何代码读取的 fallback_endpoint / fallback_branch。
//
// 判据刻意严格：只有**恰好等于历史缺省/镜像**的地址会被改写；玩家自己填的第三方源一律不动
// （"只支持自定义编辑"）。改写会写进日志，不做静默换源。
var retiredUpdateEndpoints = []string{
	"https://github.com/suiyuxuan64-ship-it/115", // 2026-09-25 缺省（GitHub 镜像旧名）
	"https://github.com/KinkOwO/115",             // 2026-10-05 缺省（同一仓库改名后）
	"https://gitgud.io/RicardoLz/115",            // 已删除的服务端侧备用（镜像）源
}

// retiredSelfUpdateEndpoints 是已删除的启动器自更新备用（镜像）源地址（同上）。
var retiredSelfUpdateEndpoints = []string{
	"https://gitgud.io/RicardoLz/115us-dfolauncher",
}

// trimEndpoint 把地址收敛成可比较的形态：去空白与结尾斜杠（设置文件是手改得到的，两种写法都要认）。
func trimEndpoint(endpoint string) string {
	return strings.TrimRight(strings.TrimSpace(endpoint), "/")
}

// IsRetiredUpdateEndpoint 报告地址是不是"已被删除的历史服务端侧源"（见 retiredUpdateEndpoints）。
func IsRetiredUpdateEndpoint(endpoint string) bool {
	return containsEndpoint(retiredUpdateEndpoints, endpoint)
}

// IsRetiredSelfUpdateEndpoint 报告地址是不是"已被删除的历史启动器自更新源"。
func IsRetiredSelfUpdateEndpoint(endpoint string) bool {
	return containsEndpoint(retiredSelfUpdateEndpoints, endpoint)
}

func containsEndpoint(list []string, endpoint string) bool {
	want := trimEndpoint(endpoint)
	for _, e := range list {
		if strings.EqualFold(trimEndpoint(e), want) {
			return true
		}
	}
	return false
}

// retiredEndpoint 把"已删除的历史源地址"换成当前唯一缺省地址（读设置时的口径）。
//
// 为什么在**读**的时候也要换：光靠启动时改写设置文件挡不住"这一轮还没改写就先用了一次老地址"
// （写盘可能失败、CLI 路径不经过界面启动流程）。判据只认**恰好等于**历史缺省/镜像的地址，
// 玩家自定义的第三方源原样返回（那是"只支持自定义编辑"的口径）。
func retiredEndpoint(endpoint, replacement string) string {
	if containsEndpoint(retiredUpdateEndpoints, endpoint) || containsEndpoint(retiredSelfUpdateEndpoints, endpoint) {
		return replacement
	}
	return endpoint
}

// MigrateLegacySources 把设置文件里**已删除的源**改写成当前唯一源，并清掉已不再被读取的
// fallback_* 字段（一次性、幂等）。
//
// 口径（业主 2026-10-07「修复更新源…其他的源删除，默认为主源」）：
//   - update.endpoint 恰好等于 retiredUpdateEndpoints 里某一项 → 改写成 defaultUpdateEndpoint；
//   - selfupdate.endpoint 恰好等于 retiredSelfUpdateEndpoints 里某一项 → 改写成 defaultSelfUpdateEndpoint；
//   - 两个段里的 fallback_endpoint / fallback_branch 一律**删除**：自动回退功能已移除，
//     留着这两个键只会让玩家以为它们还有用（读取方已全部删除，改不改都不影响行为）；
//   - 玩家自己填的第三方源一律不动（只支持自定义编辑）；
//   - 走 UpdateSettings 的"读 → 改 → 写"，其余字段一个不丢；
//   - 幂等：没有可改/可删的东西时**连盘都不写**，返回空串（不会反复刷日志）。
//
// 返回若干条"已改写"的说明（每条一行，没有改动时为空串），由调用方原样写进日志；
// err 只在写盘失败时非空 —— 那种情况下 retiredEndpoint 仍会把老地址按当前缺省用，功能不受影响。
func MigrateLegacySources(root string) (notice string, err error) {
	d, err := LoadSettings(root)
	if err != nil {
		return "", err
	}
	var lines []string
	upd, _ := d.GetAny("update").(map[string]any)
	if cur, _ := upd["endpoint"].(string); IsRetiredUpdateEndpoint(cur) {
		lines = append(lines, fmt.Sprintf("服务端更新源已固定为主源：%s（原 %s 是已删除的历史源/镜像）",
			defaultUpdateEndpoint, strings.TrimSpace(cur)))
	}
	su, _ := d.GetAny("selfupdate").(map[string]any)
	if cur, _ := su["endpoint"].(string); IsRetiredSelfUpdateEndpoint(cur) {
		lines = append(lines, fmt.Sprintf("启动器更新源已固定为主源：%s（原 %s 是已删除的历史镜像）",
			defaultSelfUpdateEndpoint, strings.TrimSpace(cur)))
	}
	needs := len(lines) > 0 || hasFallbackKeys(upd) || hasFallbackKeys(su)
	if !needs {
		return "", nil
	}
	err = UpdateSettings(root, func(d *Doc) error {
		for _, sec := range []string{"update", "selfupdate"} {
			m, _ := d.GetAny(sec).(map[string]any)
			if m == nil {
				continue
			}
			delete(m, "fallback_endpoint")
			delete(m, "fallback_branch")
			d.Set(sec, m)
		}
		if upd, _ := d.GetAny("update").(map[string]any); upd != nil {
			if cur, _ := upd["endpoint"].(string); IsRetiredUpdateEndpoint(cur) {
				upd["endpoint"] = defaultUpdateEndpoint
				d.Set("update", upd)
			}
		}
		if su, _ := d.GetAny("selfupdate").(map[string]any); su != nil {
			if cur, _ := su["endpoint"].(string); IsRetiredSelfUpdateEndpoint(cur) {
				su["endpoint"] = defaultSelfUpdateEndpoint
				d.Set("selfupdate", su)
			}
		}
		return nil
	})
	if err != nil {
		return "", err
	}
	if len(lines) == 0 {
		lines = append(lines, "已清掉设置文件里不再生效的 fallback_endpoint / fallback_branch（自动回退功能已移除）")
	}
	return strings.Join(lines, "；"), nil
}

// hasFallbackKeys 报告某个设置段里还有没有已废弃的 fallback_* 键。
func hasFallbackKeys(sec map[string]any) bool {
	if sec == nil {
		return false
	}
	_, a := sec["fallback_endpoint"]
	_, b := sec["fallback_branch"]
	return a || b
}

// SelfUpdateBranch 返回启动器自身更新源的缺省分支。
//
// 用途：调用方需要在"设置里的 endpoint 不可用"时回落到**缺省源**（含缺省分支），
// 而 SelfUpdateSource("") 会因"未找到整合包目录"直接返回空值，拿不到缺省分支。
func SelfUpdateBranch() string { return defaultSelfUpdateBranch }

// SettingsPath 返回启动器自身设置文件（包根 launcher.settings.json）。
func SettingsPath(root string) string {
	return filepath.Join(root, "launcher.settings.json")
}

// LoadSettings 读取设置文档（不存在时返回空文档，可安全 Set/Save）。
//
// root 为空（没找到整合包目录）时**必须报错**，不能退化成相对路径：SettingsPath("") 得到的是
// 相对文件名 "launcher.settings.json"，写设置会写到进程当前目录、调用方却拿到"成功"。
// 真实触发：repoRoot() 为空时点开发者页的模式切换 / 换更新源（审计发现）。
// 读取方（各 Getter）忽略错误并回退默认值，因此这里报错只会让**写入**失败并如实上报。
func LoadSettings(root string) (*Doc, error) {
	if strings.TrimSpace(root) == "" {
		return nil, fmt.Errorf("未找到整合包目录：无法读写启动器设置")
	}
	return Open(SettingsPath(root))
}

// WindowState 读取记忆的窗口状态；未记录时返回零值。
func WindowState(root string) (width, height int, maximized bool) {
	d, err := LoadSettings(root)
	if err != nil {
		return
	}
	win, _ := d.GetAny("window").(map[string]any)
	if win == nil {
		return
	}
	if v, ok := win["width"].(float64); ok {
		width = int(v)
	}
	if v, ok := win["height"].(float64); ok {
		height = int(v)
	}
	if v, ok := win["maximized"].(bool); ok {
		maximized = v
	}
	return
}

// SaveWindowState 记忆窗口状态（保留设置文件中的其它字段）。
func SaveWindowState(root string, width, height int, maximized bool) error {
	d, err := LoadSettings(root)
	if err != nil {
		return err
	}
	d.Set("window", map[string]any{
		"width":     width,
		"height":    height,
		"maximized": maximized,
	})
	return d.Save()
}

// UpdateSource 读取"服务端跟随更新"配置：
// 缺省指向 https://gitgud.io/fuckworld/115 的 main 分支（enabled 缺省为 true）。
// endpoint 会做有效性校验（须形如 https://host/<用户>/<仓库>）；旧配置里的本地演练源
// （如 http://127.0.0.1:8899）等无效值会被忽略并回退到缺省源，避免玩家卡在报错上。
// 写成已删除的历史源（GitHub 镜像 / RicardoLz 镜像）时按当前唯一缺省返回（见 retiredEndpoint）：
// 那些源已被业主要求删除，继续跟着它们走等于"其他源没删干净"。
// serverBranchNotice 记录最近一次"分支被改写"的原因（供界面/日志用；空串 = 没改写）。
//
// 用包级变量而不是返回值：UpdateSource 的签名被多处使用（界面、CLI、更新流程），
// 为了一个提示文案改签名会牵动一大片。这里只在**读设置**时写一次，调用方按需读。
var serverBranchNotice string

// ServerBranchOrDefault 把"服务端侧仓库的分支"规范成可用的值。
//
// 2026-10-05 业主真机（更新页报 `HTTP 404`）：设置里的 `update.branch` 被写成 `master`
// ——那是**启动器自身仓库**的分支名；服务端侧唯一的源只有 `main`，
// 于是 `…/raw/master/tools/manifest.json` 必然 404，玩家看到的就是一句裸 404。
//
// 口径（业主明确要求"别照用一个取不到的分支"）：
//   - `main` → 原样；
//   - `master`（启动器仓库的分支名误写进服务端侧）→ 改成 `main` 并留一句提示；
//   - 其它值 → 原样保留（将来真有别的分支时不硬挡），但取不到时就是如实报错（没有备用源可换）。
func ServerBranchOrDefault(branch string) string {
	branch = strings.TrimSpace(branch)
	if strings.EqualFold(branch, defaultUpdateBranch) || branch == "" {
		return defaultUpdateBranch
	}
	if strings.EqualFold(branch, "master") {
		serverBranchNotice = "服务端仓库没有 master 分支（那是启动器自身仓库的分支名），已改用 main"
		return defaultUpdateBranch
	}
	return branch
}

// ServerBranchNotice 返回最近一次分支改写的说明（空串 = 本次没有改写）。
func ServerBranchNotice() string { return serverBranchNotice }

// ServerBranchNoticeReset 清掉上一次的提示（单测与"每轮更新检查前重置"用）。
func ServerBranchNoticeReset() { serverBranchNotice = "" }

// UpdateSource 读取"服务端跟随更新"配置：endpoint / branch / enabled。
//
// 分支经 ServerBranchOrDefault 规范化：服务端仓库只有 main，设置里误写成 master
//（启动器自身仓库的分支名）时不再照用，避免更新页拿一个必然 404 的地址去取清单。
func UpdateSource(root string) (endpoint, branch string, enabled bool) {
	endpoint, branch, enabled = defaultUpdateEndpoint, defaultUpdateBranch, true
	d, err := LoadSettings(root)
	if err != nil {
		return
	}
	upd, _ := d.GetAny("update").(map[string]any)
	if upd == nil {
		return
	}
	if v, ok := upd["endpoint"].(string); ok && strings.TrimSpace(v) != "" {
		if validRepoEndpoint(v) {
			endpoint = retiredEndpoint(strings.TrimSpace(v), defaultUpdateEndpoint)
		}
	}
	if v, ok := upd["branch"].(string); ok && strings.TrimSpace(v) != "" {
		branch = ServerBranchOrDefault(strings.TrimSpace(v))
	}
	if v, ok := upd["enabled"].(bool); ok {
		enabled = v
	}
	return
}

// ReleaseSource 读取"发布仓库侧"（tools/manifest.json 与各预编译包）的**唯一源**。
//
// 读取顺序：先 update 段（正式口径），再 selfupdate 段（兼容旧整合包）；两处都没配 → 缺省主源。
// 已删除历史源时按当前缺省返回（见 retiredEndpoint）。
func ReleaseSource(root string) (endpoint, branch string) {
	if ep, br, ok := sourceField(root, "update"); ok {
		return ep, br
	}
	if ep, br, ok := sourceField(root, "selfupdate"); ok {
		return ep, br
	}
	return defaultUpdateEndpoint, defaultUpdateBranch
}

// sourceField 读某个设置段里的 endpoint / branch；整段没写或地址不合法时 ok=false。
//
// 地址判据用**宽松**的 httpEndpointOK（scheme + host），不用更新页那种"必须两段路径"的
// validRepoEndpoint：取源引擎（internal/sources.ValidRepoEndpoint）与单测里的 httptest 替身
// （形如 http://127.0.0.1:PORT，没有 /<用户>/<仓库> 两段）都按这个口径。这里若收紧，等于把
// "发布仓库侧"和"自更新侧"对同一个地址给出两种结论 —— 一侧认、一侧不认。
func sourceField(root, section string) (endpoint, branch string, ok bool) {
	d, err := LoadSettings(root)
	if err != nil {
		return "", "", false
	}
	sec, _ := d.GetAny(section).(map[string]any)
	if sec == nil {
		return "", "", false
	}
	ep, _ := sec["endpoint"].(string)
	ep = strings.TrimSpace(ep)
	if ep == "" || !httpEndpointOK(ep) {
		return "", "", false
	}
	// 已删除的历史源按当前唯一缺省用：这条路径也要换，否则预编译包与清单会继续打老地址。
	ep = retiredEndpoint(ep, defaultUpdateEndpoint)
	br, _ := sec["branch"].(string)
	return ep, strings.TrimSpace(br), true
}

// httpEndpointOK 判断"像不像一个 http(s) 源地址"，只要求 scheme + host。
//
// 与 internal/sources.ValidRepoEndpoint 同口径（两处刻意保持一致）：
// "这到底是不是一个能取东西的仓库"由第一次请求的结果说话（404 / 超时 / 解析失败都会如实报错），
// 不在这里靠路径段数猜。
func httpEndpointOK(ep string) bool {
	u, err := url.Parse(strings.TrimSpace(ep))
	if err != nil || u.Host == "" {
		return false
	}
	return u.Scheme == "http" || u.Scheme == "https"
}

// ---------- 服务端更新通道与版本 ----------
//
// 用户 2026-10-04 定义（针对**服务端源码仓库**）：
//
//	release —— 发布版本（标签 v1.0.x / release 分支）
//	dev     —— 默认分支（main）的提交记录，选某一笔提交即切到那一次提交
//
// 默认 dev：即"跟随最新"。通道本身只影响界面按哪一类 ref 列版本；真正决定同步目标的是
// update.branch（可以是分支名、标签名或提交 SHA），所以切版本 = 改它 + 走常规更新流程。
const (
	// UpdateChannelRelease 是发布通道。
	UpdateChannelRelease = "release"
	// UpdateChannelDev 是开发通道（默认）。
	UpdateChannelDev = "dev"
)

// UpdateChannel 读取"服务端更新通道"；缺省 dev。
func UpdateChannel(root string) string {
	d, err := LoadSettings(root)
	if err != nil {
		return UpdateChannelDev
	}
	upd, _ := d.GetAny("update").(map[string]any)
	if upd == nil {
		return UpdateChannelDev
	}
	if v, ok := upd["channel"].(string); ok {
		switch strings.ToLower(strings.TrimSpace(v)) {
		case UpdateChannelRelease:
			return UpdateChannelRelease
		case UpdateChannelDev:
			return UpdateChannelDev
		}
	}
	return UpdateChannelDev
}

// SetUpdateChannel 写入更新通道（保留设置文件里的其它字段）。
func SetUpdateChannel(root, channel string) error {
	ch := strings.ToLower(strings.TrimSpace(channel))
	if ch != UpdateChannelRelease && ch != UpdateChannelDev {
		return fmt.Errorf("未知的更新通道：%q", channel)
	}
	// 走 UpdateSettings：与其它设置写者（含后台重编协程写 server_binary）串行，
	// 否则"读整份 → 改 → 写整份"会把并发写者的字段静默抹掉。
	return UpdateSettings(root, func(d *Doc) error {
		upd, _ := d.GetAny("update").(map[string]any)
		if upd == nil {
			upd = map[string]any{}
		}
		upd["channel"] = ch
		d.Set("update", upd)
		return nil
	})
}

// UpdateFollowLatest 读取"是否跟随最新"（更新页那个复选框，缺省 true）。
//
// 为什么必须持久化这个"模式"，而不是靠"本地是否在最新提交上"推断：
// 2026-10-04 用户实测反馈 —— 他 20:32 更新到 main 的 5c6fb951，上游 20:48 又推了 44476491，
// 于是"本地不在最新提交上"。这**只是落后一个提交**，不是"回退"，勾选却因此被自动取消了。
// 两件不同的事必须分开记：模式（意图，存这里）与本地进度（基线，存 update-state.json）。
func UpdateFollowLatest(root string) bool {
	d, err := LoadSettings(root)
	if err != nil {
		return true
	}
	upd, _ := d.GetAny("update").(map[string]any)
	if upd == nil {
		return true
	}
	if v, ok := upd["follow_latest"].(bool); ok {
		return v
	}
	return true
}

// SetUpdateFollowLatest 写入"是否跟随最新"（保留设置文件里的其它字段）。
func SetUpdateFollowLatest(root string, follow bool) error {
	return UpdateSettings(root, func(d *Doc) error {
		upd, _ := d.GetAny("update").(map[string]any)
		if upd == nil {
			upd = map[string]any{}
		}
		upd["follow_latest"] = follow
		d.Set("update", upd)
		return nil
	})
}

// validRepoEndpoint 校验更新源是否为仓库地址（scheme://host/<用户>/<仓库>）。
func validRepoEndpoint(ep string) bool {
	u, err := url.Parse(strings.TrimSpace(ep))
	if err != nil || u.Host == "" {
		return false
	}
	if u.Scheme != "http" && u.Scheme != "https" {
		return false
	}
	segs := strings.Split(strings.Trim(u.Path, "/"), "/")
	return len(segs) >= 2 && segs[0] != "" && segs[1] != ""
}

// SetUpdateSource 保存"服务端跟随更新"源（保留设置文件里的其它字段）。
//
// endpoint 必须是通过校验的仓库地址（形如 https://host/<用户>/<仓库>），否则直接报错、
// 不落盘 —— 界面下拉/自定义输入都靠这个校验兜底，避免把坏地址写进设置导致更新失效。
func SetUpdateSource(root, endpoint, branch string) error {
	endpoint = strings.TrimSpace(endpoint)
	if !validRepoEndpoint(endpoint) {
		return fmt.Errorf("更新源地址应形如 https://host/<用户>/<仓库>")
	}
	return UpdateSettings(root, func(d *Doc) error {
		upd, _ := d.GetAny("update").(map[string]any)
		if upd == nil {
			upd = map[string]any{}
		}
		upd["endpoint"] = endpoint
		if b := strings.TrimSpace(branch); b != "" {
			upd["branch"] = b
		}
		upd["enabled"] = true
		d.Set("update", upd)
		return nil
	})
}

// ---------- 游戏模式（按角色 / 强制剧情 / 强制奥德赛） ----------

// 游戏模式取值。上游用两个入口脚本表达"强制"语义：`启动游戏.cmd` 设
// DFO_ODYSSEY_MODE=0、`启动游戏-奥德赛.cmd` 设 =1（其余逐行相同）。而角色自己的模式
// 早已写进存档（创建请求的 options[10]：剧情 0 / 奥德赛 2，见服务端
// internal/character/service.go 的 setCreationOptions），服务端在变量为空时会按角色投影。
//
// 所以默认档是"按角色"：不注入变量，让每个角色按自己的存档进入对应模式；
// 强制档只在复现问题或做对比时使用。
const (
	GameModeAuto     = "auto"     // 按角色存档（默认）
	GameModeScenario = "scenario" // 强制剧情（DFO_ODYSSEY_MODE=0）
	GameModeOdyssey  = "odyssey"  // 强制奥德赛（DFO_ODYSSEY_MODE=1）
)

// NormalizeGameMode 把任意输入收敛成合法模式；未知值一律按默认的"按角色"处理。
func NormalizeGameMode(mode string) string {
	v := strings.ToLower(strings.TrimSpace(mode))
	switch v {
	case GameModeScenario, GameModeOdyssey:
		return v
	}
	return GameModeAuto
}

// GameMode 读取当前游戏模式（缺省为按角色）。
func GameMode(root string) string {
	d, err := LoadSettings(root)
	if err != nil {
		return GameModeAuto
	}
	gm, _ := d.GetAny("game").(map[string]any)
	if gm == nil {
		return GameModeAuto
	}
	v, _ := gm["mode"].(string)
	return NormalizeGameMode(v)
}

// SetGameMode 保存游戏模式（保留设置文件里的其它字段）。
func SetGameMode(root, mode string) error {
	d, err := LoadSettings(root)
	if err != nil {
		return err
	}
	gm, _ := d.GetAny("game").(map[string]any)
	if gm == nil {
		gm = map[string]any{}
	}
	gm["mode"] = NormalizeGameMode(mode)
	d.Set("game", gm)
	return d.Save()
}

// GameModeEnv 返回该模式要注入给启动脚本（进而传给服务端）的环境变量；
// "按角色"档返回空串 —— 不设置 DFO_ODYSSEY_MODE，服务端才会走
// internal/character/odyssey.go 里"按角色存档判定"的那条分支。
func GameModeEnv(mode string) string {
	switch NormalizeGameMode(mode) {
	case GameModeOdyssey:
		return "DFO_ODYSSEY_MODE=1"
	case GameModeScenario:
		return "DFO_ODYSSEY_MODE=0"
	default:
		return ""
	}
}

// GameModeLabel 返回模式的中文显示名（界面与日志共用一套说法）。
func GameModeLabel(mode string) string {
	switch NormalizeGameMode(mode) {
	case GameModeOdyssey:
		return "强制奥德赛"
	case GameModeScenario:
		return "强制剧情"
	default:
		return "按角色（自动）"
	}
}

// ---------- 启动档位（开发者选项） ----------

// 启动档位。原生启动是默认档（只起服务端，再把启动参数直接交给客户端，不依赖
// probe.exe）；调试档走 launch_local.py 到 probe.exe 的完整链路，会安装 WFP 回环隔离并按
// 断点记录协议要点，供本地开发与排查使用（某些机器上 probe 会静默失败，所以不做默认）。
const (
	LaunchModeNative = "native" // 原生启动（默认）
	LaunchModeDebug  = "debug"  // 调试模式（probe 链路）
)

// NormalizeLaunchMode 把任意输入收敛成合法档位；未知值按原生启动处理。
func NormalizeLaunchMode(mode string) string {
	if strings.EqualFold(strings.TrimSpace(mode), LaunchModeDebug) {
		return LaunchModeDebug
	}
	return LaunchModeNative
}

// LaunchMode 读取当前启动档位（缺省为原生启动）。
func LaunchMode(root string) string {
	d, err := LoadSettings(root)
	if err != nil {
		return LaunchModeNative
	}
	gm, _ := d.GetAny("game").(map[string]any)
	if gm == nil {
		return LaunchModeNative
	}
	v, _ := gm["launch"].(string)
	return NormalizeLaunchMode(v)
}

// SetLaunchMode 保存启动档位（保留设置文件里的其它字段）。
func SetLaunchMode(root, mode string) error {
	d, err := LoadSettings(root)
	if err != nil {
		return err
	}
	gm, _ := d.GetAny("game").(map[string]any)
	if gm == nil {
		gm = map[string]any{}
	}
	gm["launch"] = NormalizeLaunchMode(mode)
	d.Set("game", gm)
	return d.Save()
}

// LaunchModeLabel 返回启动档位的中文显示名。
func LaunchModeLabel(mode string) string {
	if NormalizeLaunchMode(mode) == LaunchModeDebug {
		return "调试模式（probe 链路）"
	}
	return "原生启动"
}

// ---------- 客户端退出后自动停服 ----------

// AutoStopClientExit 读取"关闭游戏客户端后自动停止服务端环境"开关。
//
// 缺省为 **true**：单机整合包的目标玩家几乎都是"点开游戏玩、玩完关掉窗口"，
// 而服务端（PG + 服务端进程）会常驻占内存与端口，忘了点「停止游戏」是常态。
// 想保持服务端常驻（例如多次重进游戏、或做联机/调试）时把它关掉即可。
//
// 注意：该字段只影响**本启动器**的行为，不写进服务端配置，也不改任何脚本。
func AutoStopClientExit(root string) bool {
	d, err := LoadSettings(root)
	if err != nil {
		return true
	}
	gm, _ := d.GetAny("game").(map[string]any)
	if gm == nil {
		return true
	}
	// 键名与 LaunchMode 等并列放在 game 段下；类型不对（被手改坏）时按缺省处理，
	// 不因为一个开关读不出来就让功能退化成"永不自动停服"。
	if v, ok := gm["autoStopOnClientExit"].(bool); ok {
		return v
	}
	return true
}

// SetAutoStopClientExit 保存开关（保留设置文件里的其它字段）。
func SetAutoStopClientExit(root string, on bool) error {
	d, err := LoadSettings(root)
	if err != nil {
		return err
	}
	gm, _ := d.GetAny("game").(map[string]any)
	if gm == nil {
		gm = map[string]any{}
	}
	gm["autoStopOnClientExit"] = on
	d.Set("game", gm)
	return d.Save()
}

// ---------- 受管资源：自动替换过期依赖 ----------

// ResourcesAutoReplace 读取"启动时校验并自动替换过期/损坏的受管资源"开关。
//
// 缺省为 **true**（业主 2026-10-05 定调：玩家机器上"已存在但过期"的文件永远不会被换掉，
// 那正是"分发后大家就不行"的根因之一）。关掉后只补缺失、**不替换**已存在的过期文件，
// 留给"我自己换过服务端程序、不想被覆盖"的场景一条退路。
//
// 键位：launcher.settings.json 的 resources.autoReplace（布尔）。类型不对（被手改坏）时按缺省 true。
func ResourcesAutoReplace(root string) bool {
	d, err := LoadSettings(root)
	if err != nil {
		return true
	}
	rs, _ := d.GetAny("resources").(map[string]any)
	if rs == nil {
		return true
	}
	if v, ok := rs["autoReplace"].(bool); ok {
		return v
	}
	return true
}

// SetResourcesAutoReplace 保存开关（保留设置文件里的其它字段）。
func SetResourcesAutoReplace(root string, on bool) error {
	d, err := LoadSettings(root)
	if err != nil {
		return err
	}
	rs, _ := d.GetAny("resources").(map[string]any)
	if rs == nil {
		rs = map[string]any{}
	}
	rs["autoReplace"] = on
	d.Set("resources", rs)
	return d.Save()
}

// ---------- 动态背景（内置视频壁纸） ----------

// WallpaperEnabled 读取动态背景开关。**缺省为 true**：这是个装饰性开关，
// 默认关等于功能白做了一半（玩家得先发现左侧那个按钮）。
// 类型读不出来（设置被手改坏）时按缺省处理，不让一个坏字段把整个功能带走。
func WallpaperEnabled(root string) bool {
	d, err := LoadSettings(root)
	if err != nil {
		return true
	}
	wp, _ := d.GetAny("wallpaper").(map[string]any)
	if wp == nil {
		return true
	}
	if v, ok := wp["enabled"].(bool); ok {
		return v
	}
	return true
}

// SetWallpaperEnabled 保存动态背景开关（保留设置文件里的其它字段）。
func SetWallpaperEnabled(root string, on bool) error {
	d, err := LoadSettings(root)
	if err != nil {
		return err
	}
	wp, _ := d.GetAny("wallpaper").(map[string]any)
	if wp == nil {
		wp = map[string]any{}
	}
	wp["enabled"] = on
	d.Set("wallpaper", wp)
	return d.Save()
}

// ---------- 界面档位（简洁版 / 直观版） ----------

// 内嵌资源里同时躺着两棵界面树：<ui>/ 是本仓一路改下来的「简洁版」，
// <ui>/intuitive/ 是从上游 yh9 线并入的那套（左侧常驻导航 + Hero + 三卡仪表盘）。
// 默认档取简洁版：已装机器上玩家看到的骨架不该因为一次升级被换掉。
const (
	UiVariantSimple    = "simple"    // 简洁版（默认档）
	UiVariantIntuitive = "intuitive" // 直观版
	// uiSection 与 uiKeyVariant 是 launcher.settings.json 里那一行「界面」的落点。
	uiSection    = "ui"
	uiKeyVariant = "variant"
)

// NormalizeUiVariant 把任意输入收敛成合法档位，未知值回落默认档。
//
// 读盘走这里：设置文件可能被手工编辑，坏值不该让启动器开不出界面。
func NormalizeUiVariant(v string) string {
	switch strings.ToLower(strings.TrimSpace(v)) {
	case UiVariantIntuitive:
		return UiVariantIntuitive
	}
	return UiVariantSimple
}

// ValidUiVariant 报告 v 是否恰好是两档之一。
//
// 写盘前用它而不是 NormalizeUiVariant：切界面是业主在设置页上点出来的动作，
// 把"直观版"打成一个错字却静默存成简洁版，界面上完全看不出没切换成功。
func ValidUiVariant(v string) bool {
	switch strings.ToLower(strings.TrimSpace(v)) {
	case UiVariantSimple, UiVariantIntuitive:
		return true
	}
	return false
}

// UiVariant 返回当前界面档位（缺省为简洁版）。
func UiVariant(root string) string {
	d, err := LoadSettings(root)
	if err != nil {
		return UiVariantSimple
	}
	sec, _ := d.GetAny(uiSection).(map[string]any)
	v, _ := sec[uiKeyVariant].(string)
	return NormalizeUiVariant(v)
}

// SetUiVariant 保存界面档位（保留设置文件里的其它字段）；非法值直接报错、不落盘。
func SetUiVariant(root, variant string) error {
	if !ValidUiVariant(variant) {
		return fmt.Errorf("未知的界面档位：%q（只接受 %s 与 %s）", variant, UiVariantSimple, UiVariantIntuitive)
	}
	// 走 UpdateSettings：GM 窗口那边每次连接概览都会写同一份设置文件（account.remember），
	// 主窗口这一下点击不该因为"那一刻正好被它改过"就失败 —— 写锁内重读再改，只替换 ui.variant 这一行。
	return UpdateSettings(root, func(d *Doc) error {
		sec, _ := d.GetAny(uiSection).(map[string]any)
		if sec == nil {
			sec = map[string]any{}
		}
		sec[uiKeyVariant] = NormalizeUiVariant(variant)
		d.Set(uiSection, sec)
		return nil
	})
}

// UiVariantLabel 返回档位的中文显示名（设置页与日志共用一套说法）。
func UiVariantLabel(v string) string {
	if NormalizeUiVariant(v) == UiVariantIntuitive {
		return "直观版"
	}
	return "简洁版"
}

// ---------- 会话能力探测 ----------

// ServerSupportsPerRoleMode 报告服务端是否支持"按角色判定模式"。
//
// 2026-10-05 业主决策"最小预装环境、没有 python、不留回退"之后，本函数对非空 root **恒为 true**：
//   - 启动链只剩一条 —— 服务端的 Go 编排（dfolauncher launch）。它固定用类型 22 的登录 fixture、
//     常驻挂载奥德赛组件，模式一律由角色存档投影决定（服务端 internal/character/odyssey.go 的空变量
//     分支），根本不再看 DFO_ODYSSEY_MODE；
//   - 以前那套判据是读 `dfo_probe_tools/channel_probe.py` 里有没有 `odyssey_mode` 变量，据此决定
//     "服务端太旧 → 自动降级为强制奥德赛"。那个 .py 文件已不属于运行链，继续读它只会把"缺 Python 文件"
//     误判成"服务端过旧"，进而触发一条**已按业主指示删除的回退路线**。
//
// 保留函数签名只是不想动调用点结构；后续彻底清理时可直接内联掉。
func ServerSupportsPerRoleMode(root string) bool {
	return root != ""
}

// SelfUpdateSource 读取"启动器自身"的更新源（v1.2 自更新）；
// 缺省为独立发布仓库（settings.selfupdate.endpoint / branch 可覆盖）。
// 已删除的历史镜像源按当前唯一缺省返回（见 retiredEndpoint）。
func SelfUpdateSource(root string) (endpoint, branch string) {
	endpoint, branch = defaultSelfUpdateEndpoint, defaultSelfUpdateBranch
	d, err := LoadSettings(root)
	if err != nil {
		return
	}
	su, _ := d.GetAny("selfupdate").(map[string]any)
	if su == nil {
		return
	}
	if v, ok := su["endpoint"].(string); ok && strings.TrimSpace(v) != "" {
		endpoint = retiredEndpoint(strings.TrimSpace(v), defaultSelfUpdateEndpoint)
	}
	if v, ok := su["branch"].(string); ok && strings.TrimSpace(v) != "" {
		branch = strings.TrimSpace(v)
	}
	return
}

// ---------- 启动器自更新源：**没有源切换**（业主 2026-10-07 定稿） ----------
//
// 这里以前有"内置两项 + 手动切换 + 自动回退备用源"那一套：srcKey / 选项清单 / 备用源写入器。
// 业主已明确「不支持源切换功能（禁用即可，只支持自定义编辑），不再支持源自动回退到备用源」，
// 所以整块被删掉。启动器自更新只有一个内置源（见 defaultSelfUpdateEndpoint）；玩家要自定义
// 就手工编辑 launcher.settings.json 的 selfupdate.endpoint / branch（SelfUpdateSource 照读）。

// SetSelfUpdateSource 保存"启动器自身更新源"（写 selfupdate.endpoint / branch）。
//
// 校验与 SetUpdateSource 同口径：必须是通过校验的仓库地址，否则直接报错、不落盘 ——
// 坏地址写进设置会让自更新永远取不到清单，而玩家只会看到一句"取不到 version.json"。
//
// ⚠️ 界面上已**没有**对应的切换控件（源切换功能按业主要求禁用）；保留本函数是给
// 手工编辑设置文件与既有调用点（CLI/脚本）留一条自定义出口，源语义只有一个。
func SetSelfUpdateSource(root, endpoint, branch string) error {
	endpoint = strings.TrimSpace(endpoint)
	if !validRepoEndpoint(endpoint) {
		return fmt.Errorf("更新源地址应形如 https://host/<用户>/<仓库>")
	}
	return UpdateSettings(root, func(d *Doc) error {
		su, _ := d.GetAny("selfupdate").(map[string]any)
		if su == nil {
			su = map[string]any{}
		}
		su["endpoint"] = endpoint
		if b := strings.TrimSpace(branch); b != "" {
			su["branch"] = b
		}
		d.Set("selfupdate", su)
		return nil
	})
}

// ---------- 新手指引（首次打开时的操作巡览） ----------

// OnboardingDone 报告新手指引是否已经走过（缺省 false → 首次打开时演示一遍）。
//
// 为什么记在设置文件而不是 WebView 的 localStorage：设置文件跟着启动器/整合包走，
// 玩家清了 WebView 数据或换机器时语义仍然正确（"这台机器上有没有被带着走过一遍"）。
func OnboardingDone(root string) bool {
	d, err := LoadSettings(root)
	if err != nil {
		return false
	}
	ob, _ := d.GetAny("onboarding").(map[string]any)
	if ob == nil {
		return false
	}
	v, _ := ob["done"].(bool)
	return v
}

// SetOnboardingDone 记录新手指引状态（保留设置文件里的其它字段）。
func SetOnboardingDone(root string, done bool) error {
	d, err := LoadSettings(root)
	if err != nil {
		return err
	}
	ob, _ := d.GetAny("onboarding").(map[string]any)
	if ob == nil {
		ob = map[string]any{}
	}
	ob["done"] = done
	d.Set("onboarding", ob)
	return d.Save()
}

// UpdateSettings 在写锁内对 launcher.settings.json 做一次"读 → 改 → 写"。
//
// 凡是要改设置文件的调用方都应当走这里，而不是自己 LoadSettings + d.Save()：
// 丢更新发生在"读"与"写"之间（见 config.go 里 saveMu 的注释），只在 Save 里加锁挡不住。
// fn 在锁内执行，只能改传入的文档，不要再调 UpdateSettings/UpdateLauncherFile（会自锁死）。
//
// root 为空时和 LoadSettings 一样先报错：SettingsPath("") 得到的是相对文件名，写设置会写进
// 进程的当前目录（测试里实测落在 internal/config/ 下），而调用方拿到的是"成功"。
func UpdateSettings(root string, fn func(*Doc) error) error {
	if strings.TrimSpace(root) == "" {
		return fmt.Errorf("未找到整合包目录：无法写入启动器设置")
	}
	return updateFile(SettingsPath(root), fn)
}
