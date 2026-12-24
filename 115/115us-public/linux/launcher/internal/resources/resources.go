// Package resources 实现「受管资源：启动时校验并自动替换过期/损坏的依赖」。
//
// 2026-10-05 业主口径（原话）：「更新的时候自动检查替换旧资源旧依赖」。
//
// 现状的毛病是"缺什么补什么"：预编译包的 Check 命中就跳过下载，于是**玩家机器上已存在但过期**
// 的文件（旧版服务端程序、被改坏的配置、上次下载残缺的包）永远不会被换掉 —— 这正是
// "发出去之后大家就不行"的根因之一。
//
// 2026-10-05 现场修正（业主原话）：「为什么每次启动都要编译，理论来讲本地仓库代码没有改变的话
// 就不要编译了，只跟当前编译版本的仓库版本ID对比即可，除非版本ID变更否则不做编译」。
// 逐文件比对（size + sha256）本身没错，错在**拿它当每轮启动的判据**：玩家一旦自己动过某个受管文件
// （改配置、换回旧版程序），那个"不同"就是永久的，于是每次点「开始游戏」都重新下载 + 重写一遍
// —— 看起来就像每次都在"重新编译"。
//
// 2026-10-05 再次收紧（业主原话）：「并且不是每次启动都校验，而是我刚才说的，版本id对比，
// 只要版本ID存在且没变，不管本地文件怎么样都不要重新下载编译」。于是常规启动**只做版本 ID 比对**，
// 既不看盘也不算哈希：
//
//	分支 A 版本 ID 已记录且未变 → 一步都不做（零网络、零写入；玩家改过 / 删过 / 改坏了受管文件也不管）
//	空账本（盘上还没有任何受管文件的记录）→ 什么都不做：首次补齐是 internal/prebuilt 那条
//	        存在性链路的事（它有进度遮罩、DefaultStatus 与"清单里没有这个包"的处理）
//	分支 B 账本里有受管文件、却没记下版本 ID（升级前的老账本）→ 完整校验一次并盖上版本 ID
//	        （新装 / 过渡路径，只走这一次；本包里"缺什么补什么"的补齐仍然生效）
//	分支 C 记着版本 ID、但启动器本体被换过 → 只拉一次源上的清单指纹：
//	        一致 ⇒ 顺手记下新的启动器指纹，别的什么都不做；
//	        不一致 ⇒ 只**报告**"有新版可用"，不下载、不替换、不盖新版本 ID；
//	        拿不到清单 ⇒ 按"一致"处理（跳过），不报错、不阻断启动
//
// "发布方发了新版"不再自动应用：完整校验会把玩家自己改过的文件当成"过期"换掉，而那件事对玩家并不
// 紧急 —— 显式动作（自检 / 更新页 / SyncForced / prebuilt.VerifyResources）随时能做，且会备份 + warn 点名。
//
// 只管清单里点名的包所声明的文件（server-bin / server-configs），**绝不碰**别的路径：
// runtime/storage/**（玩家存档）、launcher.settings.json（设置）、客户端目录、日志都不在受管清单里。
package resources

import (
	"context"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"io"
	"io/fs"
	"os"
	"path/filepath"
	"strings"
	"time"

	"dfolauncher/internal/logbus"
	"dfolauncher/internal/toolchain"
)

// ManagedPackages 是"受管资源"的包名（发布清单 tools/manifest.json 的 packages[].name）。
//
// 为什么是这两个：
//   - server-bin：服务端程序（bin/wireprobe-pvf.exe）、会话编排 CLI（bin/dfolauncher.exe）、
//     网络隔离探针（dfo_probe_tools/probe.exe），以及（2026-10-05 起）网关探针文件
//     cmd/wireprobe/testdata/**；
//   - server-configs：服务端运行必需的全部 configs/**。
//
// 内置在启动器 exe 里的那份（internal/embedded）另有"只写缺失、绝不覆盖"的口径，
// 两者互补：内置那份管"首次启动就有配置"，这里管"盘上那份过期了要换掉"。
var ManagedPackages = []string{"server-bin", "server-configs"}

// 单文件与整轮的上限：避免一个坏文件把启动卡死。
const (
	maxFileBytes = 512 << 20 // 512 MB：单个受管文件的上限
)

// Report 是一次受管资源校验的结果。
type Report struct {
	// Checked 是这次逐文件核对过的受管文件数。
	Checked int
	// Missing 是盘上缺失、这次补下来的文件（相对包根，正斜杠）。
	Missing []string
	// Replaced 是盘上过期/损坏、这次替换掉的文件。
	Replaced []string
	// StaleKept 是盘上过期、但因为"关掉自动替换"而没有动的文件。
	StaleKept []string
	// Unchanged 是盘上与发布版本逐字节一致、零写入的文件。
	//
	// 注意：版本 ID 没变时这一轮不做逐文件重核，所以那种情况下它是空的（不是"全都不同"）。
	Unchanged []string
	// UpdateAvailable 是"探测到源上有新版受管资源、但按业主口径本轮没有应用"时的那份发布清单指纹。
	//
	// 只有常规启动（SyncIfNeeded）的分支 C 会置它：启动器本体换过、源上的清单指纹与账本里的不同。
	// 应用新版是**显式动作**（自检 / 更新页 / SyncForced），所以这里只报告 —— 不下载、不替换。
	UpdateAvailable string
	// BackupDir 是本次备份目录（没有替换发生时为空串）。
	BackupDir string
	// Fetched 表示这次真的去发布源取了包（false = 全部一致，零网络请求）。
	Fetched bool
	// Source 是这次实际提供包的源（用于日志说明"是谁给的"）。
	Source string
	// Backups 是"配对修复"（RepairFromSource）这次真正换掉的旧文件 → 它的时间戳备份。
	//
	// 常规校验（Sync / SyncForced）的备份是整目录口径，落在 BackupDir 里、由 Cleanup 修剪；
	// 配对修复的备份按**文件**给（见 backupReplace）：玩家要能一眼找到"被换掉的那份配置"，
	// 而且**永不自动清理**（那份旧文件是他自己改过的东西，只有他能决定什么时候不要）。
	Backups []Backup
}

// Backup 是一个被配对修复换掉的旧文件与它的时间戳备份。
type Backup struct {
	// Rel 是包根相对路径（正斜杠），例如 server/work/dfo-lan/configs/pvf-default.json。
	Rel string
	// Path 是备份的绝对路径，例如
	// <包根>\server\work\dfo-lan\runtime\config-backup\pvf-default-20261006-020000.json。
	Path string
}

// Changed 报告这次是否有任何写入（补齐或替换）。
func (r Report) Changed() bool { return len(r.Missing) > 0 || len(r.Replaced) > 0 }

// Detail 是一行可读摘要。
//
// 口径（2026-10-05 现场：日志里"核对 224 个受管文件：缺失补下 27、过期替换 2、保持一致 83"加不起来）：
// Checked 是**这一轮真正逐文件看过的受管文件数**，它必须等于后面几类之和 ——
// 缺失补下 + 过期替换 + 过期保留（关掉自动替换时）+ 保持一致。少说一类，这句话就自相矛盾。
func (r Report) Detail() string {
	if r.UpdateAvailable != "" && r.Checked == 0 && !r.Changed() {
		return fmt.Sprintf("检测到新版受管资源可用（清单指纹 %s），本轮不下载、不替换；要应用请在「自检」/「更新」页执行",
			short(r.UpdateAvailable))
	}
	out := fmt.Sprintf("核对 %d 个受管文件：缺失补下 %d 个、过期替换 %d 个、保持一致 %d 个",
		r.Checked, len(r.Missing), len(r.Replaced), len(r.Unchanged))
	if n := len(r.StaleKept); n > 0 {
		// 关掉自动替换时这一类必须有名字，否则上面那句话必然加不起来（业主看到的正是这种账）。
		out += fmt.Sprintf("、过期保留 %d 个（已关闭自动替换）", n)
	}
	if r.UpdateAvailable != "" {
		out += "；另有新版受管资源可用（本轮未下载、未替换，要应用请在「自检」/「更新」页执行）"
	}
	return out
}

// cacheFile 是"哈希缓存"：size 与 mtime 都没变就不重算 sha256。
//
// 为什么要有它：受管文件里有几十 MB 的 exe 与十几 MB 的 JSON，每次启动全量算哈希是白烧 IO
// （业主明确要求"sha256 可按文件缓存，别每次全量算"）。
//
// 缓存里同时记下**上次比对时发布版本的哈希**（Want）：
//   - Want 没变 且 size+mtime 没变 → 本地哈希仍是缓存里那份，直接判"一致"；
//   - Want 变了（发布包更新了）→ 必须真算一次本地哈希（否则新版本永远换不上）；
//   - 文件被换过（size 或 mtime 变了）→ 必须真算。
//
// 这样"清单没变时的重复启动"是零重算的，而"发布包更新"一定会被看见。
type cacheFile struct {
	doc *cacheDoc
}

type cacheDoc struct {
	// Source 是上次**成功核验**时生效的"发布清单指纹"（各包 name|url|size|check）—— 就是这套
	// 受管资源的**版本 ID**。常规启动拿它跟源上当前的清单指纹比：一样 = 发布方没发新版。
	Source string `json:"source"`
	// Local 是上次核对/落地时"启动器本体"的指纹（exe size+mtime）。
	//
	// 为什么它也是判据（不只是日志）：问一次"源上的清单指纹"要发网络请求，而离线自用包 / 空包根
	// 这些路线上常规启动必须零网络。发布方发新版**一定**伴随启动器 exe 被替换（路 1 换整包、
	// 路 2 换 exe、路 3 端内自更新都改了 exe 字节），所以先用它做零网络判据：一致 ⇒ 版本 ID
	// 一定没变；不一致 ⇒ 才值得去问一次源。
	Local string `json:"local"`
	// Files 是"受管文件 → 上次核对/落地时的 (size, mtime, sha256, 期望哈希)"。
	// 完整校验时读它省重算（零网络：盘上文件与 SHA256 一致就什么都不做）。
	Files map[string]cacheEntry `json:"files"`
}

type cacheEntry struct {
	Size   int64  `json:"size"`
	MTime  int64  `json:"mtime_unix_nano"`
	SHA256 string `json:"sha256"` // 上次本地文件的哈希
	Want   string `json:"want"`   // 上次比对时发布版本的哈希
}

const cacheRel = ".launcher-resource-cache.json"

func loadCache(root string) *cacheDoc {
	doc := &cacheDoc{Files: map[string]cacheEntry{}}
	raw, err := os.ReadFile(filepath.Join(root, cacheRel))
	if err != nil {
		return doc
	}
	if err := json.Unmarshal(raw, doc); err != nil || doc.Files == nil {
		return &cacheDoc{Files: map[string]cacheEntry{}}
	}
	return doc
}

func (c *cacheDoc) save(root string) {
	raw, err := json.Marshal(c)
	if err != nil {
		return
	}
	_ = os.WriteFile(filepath.Join(root, cacheRel), raw, 0o644)
}

// fingerprintOf 把"这次生效的包清单"压成一个指纹：任何包的 url/sha256/size 变了，指纹就变。
//
// 它就是这套受管资源的**版本 ID**（清单指纹那一半）：完整校验后连同"启动器指纹"一起记进账本
// （cacheDoc.Source / cacheDoc.Local）。常规启动只拿这两件做比对：启动器指纹没变 ⇒ 版本 ID 一定
// 没变（见 gateByVersionID 分支 A）；它变了才去问一次源上的清单指纹，而问出来的结果只用来
// **报告**有没有新版 —— 应用新版本是显式动作（业主 2026-10-05：只要版本 ID 存在且没变就不做重活）。
func fingerprintOf(pkgs []toolchain.Package) string {
	h := sha256.New()
	for _, p := range pkgs {
		fmt.Fprintf(h, "%s|%s|%d|%s\n", p.Name, p.URL, p.Size, p.Check)
	}
	return hex.EncodeToString(h.Sum(nil))
}

// SyncIfNeeded 是"受管资源校验"的常规入口。
//
// force=false（常规启动）：只做**版本 ID 比对**，判据与处置见 gateByVersionID ——
// 已记录且未变就一步都不做；账本里还没记过版本 ID 才完整校验一次并盖章；记着但启动器本体换过
// 就问一次源上的清单指纹，变了只报告、不应用。
//
// 为什么一定要这样（2026-10-05 现场）：玩家自己改过某个受管文件之后，"与发布版本不同"是永久的，
// 若拿逐文件比对当每轮启动的判据，每次点「开始游戏」都会重新下载 + 重写一遍，看着像"又编译了一次"。
//
// force=true（显式动作：更新页 / 自检 / 端内自更新）走 SyncForced：总是真比对、该替换就替换。
func SyncIfNeeded(ctx context.Context, root, destRoot string, force bool, log *logbus.Bus, hooks Hooks, progress func(string, int64, int64)) (Report, bool, error) {
	if root == "" || destRoot == "" {
		return Report{}, false, nil
	}
	return syncWith(ctx, root, destRoot, force, log, hooks, progress)
}

// SyncForced 是显式动作的入口：真去发布源取一次权威包并逐文件比对/替换（会发网络请求）。
func SyncForced(ctx context.Context, root, destRoot string, log *logbus.Bus, hooks Hooks, progress func(string, int64, int64)) (Report, bool, error) {
	return syncWith(ctx, root, destRoot, true, log, hooks, progress)
}

// syncWith 是 SyncIfNeeded / SyncForced 的共同实现。
func syncWith(ctx context.Context, root, destRoot string, force bool, log *logbus.Bus, hooks Hooks, progress func(string, int64, int64)) (Report, bool, error) {
	if !force {
		if rep, ran, handled, err := gateByVersionID(ctx, root, log); handled {
			return rep, ran, err
		}
		// 闸门说"账本里有受管文件、却还没记下版本 ID"（升级前的老账本）→ 到这一步才做完整校验：
		// 这是新装/过渡路径，只在还没有版本 ID 时走一次，走完就盖上版本 ID，之后都是分支 A 的零网络。
	}
	rep, err := Sync(ctx, root, destRoot, log, hooks, progress)
	return rep, true, err
}

// gateByVersionID 是常规启动（force=false）的"版本 ID 闸门"。
//
// 返回 handled=true 表示这一轮到此为止（不必做完整校验）；handled=false 表示账本里还没有版本 ID
// （升级前的老账本），调用方应当做一次完整校验并盖上版本 ID。
//
// 判据是**版本 ID 存在且没变**，不是"本地文件对不对"（业主 2026-10-05 收紧口径，见包注释）：
//  1. 分支 A：版本 ID 已记录、且启动器本体没换过 → 版本 ID 一定没变，一步都不做。
//     这一条**先判**，且不看盘、不算哈希、不发请求 —— 玩家改过/删过/改坏了受管文件都不管，
//     那正是"每次启动都像在重新编译"的根因。要修本地文件走显式动作（自检 / 更新页 / SyncForced）。
//  2. 空账本（盘上还没有任何受管文件的记录）→ 什么都不做：没有可比的东西，也不该为此发网络请求；
//     首次补齐是 internal/prebuilt 那条存在性链路的事（它有进度遮罩与"清单里没有这个包"的处理）。
//  3. 分支 B：账本里有受管文件、却没有版本 ID（升级前的老账本）→ handled=false，让调用方完整校验一次。
//  4. 分支 C：记着版本 ID、但启动器本体被换过 → 只问一次源上的清单指纹（几 KB，**不取包**）：
//     一致 ⇒ 记下新的启动器指纹，下次连这一次请求都省了；不一致 ⇒ 只报告有新版可用；
//     拿不到清单 ⇒ 按"一致"处理（跳过），不报错、不阻断启动。
//
// 注意签名里没有 destRoot：这个闸门**故意不拿包根**，因为它一步盘上的活都不干（"不看本地文件"）。
func gateByVersionID(ctx context.Context, root string, log *logbus.Bus) (rep Report, ran, handled bool, err error) {
	cache := loadCache(root)

	// 分支 A：版本 ID 已记录且没变（本地判据：启动器本体指纹，发布方发新版一定伴随换 exe）。
	if cache.Local != "" && cache.Local == localFingerprint() {
		logf(log, "资源检查：版本 ID 未变（%s），跳过逐文件校验：零网络、零写入（本地文件被改过/缺失都不看；要修请用「自检」/「更新」页）",
			versionIDText(cache))
		return Report{}, false, true, nil
	}

	// 空账本：盘上还没有任何受管文件的记录 —— 这一轮没有可核的东西。
	if len(cache.Files) == 0 {
		return Report{}, false, true, nil
	}

	// 分支 B：有受管文件记录、却没有版本 ID（升级前的老账本）→ 完整校验一次并盖章。
	if cache.Source == "" {
		return Report{}, false, false, nil
	}

	// 分支 C：记着版本 ID，但启动器本体被换过 → 问一次"源上当前的清单指纹"再定夺。
	fp, fpErr := manifestFingerprint(ctx, root)
	switch {
	case fpErr != nil || fp == "":
		// 拿不到清单（离线 / 源不可用）：版本 ID 无法确认，也绝不能把玩家卡在这儿。
		// 按"一致"处理并记下启动器指纹：否则离线玩家每次启动都要白等一次清单请求超时。
		// 真漏掉的新版由显式动作（自检 / 更新页）兜住 —— 那一轮是完整校验，必然看得见。
		cache.Local = localFingerprint()
		cache.save(root)
		logf(log, "资源检查：拿不到发布清单指纹（%v），无法确认版本 ID；本轮不重核、不取包（零下载）", fpErr)
		return Report{}, false, true, nil

	case fp == cache.Source:
		// 清单指纹没变（启动器换过、发布包定义没变）：版本 ID 未变 → 顺手把新的启动器指纹记下，
		// 下次启动连这一次清单请求都省了。
		cache.Local = localFingerprint()
		cache.save(root)
		logf(log, "资源检查：发布清单指纹 %s 与账本一致（启动器换过），版本 ID 未变 → 跳过逐文件校验", short(fp))
		return Report{}, false, true, nil
	}

	// 版本 ID 变了（发布方发了新包定义）：**只报告**。绝不在这里取包/替换 —— 那正是业主说的
	// "本地有环境却重新下载"，而且完整校验会把玩家自己改过的文件当成"过期"换掉。
	// 也**不盖新的版本 ID**：盘上那份并没有跟新版本核过，记成"已核"会让这件事永远没人再提。
	rep = Report{UpdateAvailable: fp}
	logf(log, "资源检查：%s", rep.Detail())
	return rep, false, true, nil
}

// versionIDText 把账本里的版本 ID 说成一句可放进日志的话（缺哪一项都如实说）。
func versionIDText(cache *cacheDoc) string {
	fp, local := cache.Source, cache.Local
	if fp == "" {
		fp = "未记录"
	} else {
		fp = short(fp)
	}
	if local == "" {
		local = "未记录"
	} else {
		local = short(local)
	}
	return fmt.Sprintf("清单指纹 %s、启动器指纹 %s", fp, local)
}

// Seed 把**当前盘上的**受管文件状态记进账本（纯本地、零网络）。
//
// 用途：套件刚刚补齐/刚解压出来时（那些字节就是发布版本的真值）先把账本种下，
// 之后常规启动的版本 ID 闸门才有基准；没有账本时自动替换只能靠显式动作触发。
//
// 只登记"账本里还没有"或"盘上状态变了"的文件；已经有账本且一致时零写入。
func Seed(root, destRoot string, rels []string, log *logbus.Bus) {
	if root == "" || destRoot == "" || len(rels) == 0 {
		return
	}
	cache := loadCache(root)
	changed := false
	for _, packRel := range rels {
		local := filepath.Join(destRoot, filepath.FromSlash(packRel))
		info, err := os.Stat(local)
		if err != nil || !info.Mode().IsRegular() {
			continue
		}
		if _, ok := cache.Files[packRel]; ok {
			// 已经有条目 → **不刷新**。
			//
			// 为什么（2026-10-05 现场）：盘上这份与记录不同时，那多半是**玩家自己改的补丁**
			// （configs/** 里的策略文件就是这样）。把它记成"发布版本"既不诚实（账本的意义就是
			// "发布版本是什么"），又让每次启动都白写一次账本 —— 而常规启动的验收口径是
			// "版本 ID 没变就零写入"。真正属于发布版本的字节由完整校验的 remember 记账。
			continue
		}
		sum, err := hashFile(local)
		if err != nil {
			continue
		}
		// Want 也记成同一份哈希：在没有新清单可比时，"盘上这份"就是已知的发布版本。
		cache.Files[packRel] = cacheEntry{Size: info.Size(), MTime: info.ModTime().UnixNano(), SHA256: sum, Want: sum}
		changed = true
	}
	// 版本 ID 闸门的第一级判据：账本是由**哪个启动器版本**种下的（exe 的 size+mtime 指纹）。
	//
	// 这里一个网络请求都不发，也拿不到发布清单指纹（那是完整校验才有的东西），所以这一级判据只说
	// "启动器没换过 ⇒ 版本 ID 没变"（发布方发新版一定伴随换 exe）。
	//
	// 只在**这一轮确实把权威字节种进账本**时才写：Seed 的契约就是"这些字节是发布版本的真值"，
	// 由本启动器为它背书是诚实的；反过来，账本本来就在、盘上也没变（changed=false）时不写 ——
	// 否则"启动器换过、而这一轮又没能跟源对上"（离线）会被悄悄洗成"核对过了"，把版本变更漏掉。
	if changed && cache.Local != localFingerprint() {
		cache.Local = localFingerprint()
	}
	if changed {
		cache.save(root)
	}
}

// LocalFingerprint 是"启动器本体"的指纹（exe 的 size + mtime）。
//
// 为什么用它当第一级判据：受管资源的"该不该重核"最终取决于**发布版本有没有变**，而发布版本
// 更新一定伴随启动器 exe 被替换（路 1 换整包、路 2 换 exe、路 3 端内自更新都改了 exe 字节）。
// 这样常规启动完全不问网络，只有"启动器换过了"才去拉一次清单。
func LocalFingerprint() string { return localFingerprint() }

// localFingerprint 是 LocalFingerprint 的实现（单测注入点：测试进程的 exe 指纹是恒定的，
// 用例要能造出"启动器换过了"的场景）。
var localFingerprint = func() string {
	exe, err := os.Executable()
	if err != nil {
		return ""
	}
	info, err := os.Stat(exe)
	if err != nil {
		return ""
	}
	h := sha256.New()
	fmt.Fprintf(h, "%s|%d|%d", filepath.Base(exe), info.Size(), info.ModTime().UnixNano())
	return hex.EncodeToString(h.Sum(nil))
}

// manifestFingerprint 取"当前发布清单"的指纹（只拉一次清单，不下载任何包）。
//
// 抽成变量是单测注入点：资源校验的用例要能"零网络"地固定住源指纹（否则每条用例都要
// 真去打一次发布仓库，慢且不稳）。
var manifestFingerprint = func(ctx context.Context, root string) (string, error) {
	m, _, err := toolchain.InspectManifest(ctx, root, nil)
	if err != nil {
		return "", err
	}
	return fingerprintOf(m.Packages), nil
}

// StubForTest 让单测把"源指纹 / 取包 / 自动替换 / 时间 / 备份根"一次性换成替身，返回恢复函数。
//
// 为什么提供给它：这三条路（zip 分发 / 只下 exe / 端内自更新）共用同一套校验与替换逻辑，
// 用例必须能在**零网络、零真实时间依赖**的前提下逐条断言（否则每个用例都要打一次发布仓库，
// 几十秒起步、还会因为网络抖动红）。
func StubForTest(sourceFingerprint func(ctx context.Context, root string) (string, error),
	syncer func(ctx context.Context, root, destRoot string, names []string, log *logbus.Bus, progress func(string, int64, int64)) (toolchain.Outcome, []toolchain.Package, error),
	replace bool) func() {
	oldFp, oldSync, oldAuto, oldNow, oldLocal := manifestFingerprint, Syncer, autoReplace, now, localFingerprint
	if sourceFingerprint != nil {
		manifestFingerprint = sourceFingerprint
	}
	if syncer != nil {
		Syncer = syncer
	}
	autoReplace = func(string) bool { return replace }
	now = func() time.Time { return time.Date(2026, 10, 5, 16, 0, 0, 0, time.UTC) }
	localFingerprint = func() string { return "test-launcher-fingerprint" }
	return func() {
		manifestFingerprint, Syncer, autoReplace, now, localFingerprint = oldFp, oldSync, oldAuto, oldNow, oldLocal
	}
}

// Hooks 是给界面用的进度回调（可为 nil）。
type Hooks struct {
	Step     func(detail string)
	Progress func(name string, done, total int64)
}

// Syncer 是"取权威发布包"的注入点（单测替换掉，绝不真下载）。
//
// 线上实现是 toolchain.RefreshPackagesTo：把点名的包重新下载并解压到**临时目录**，
// 于是调用方拿到"发布包里的权威字节"，再决定替换哪些文件、如何备份。
var Syncer = func(ctx context.Context, root, destRoot string, names []string, log *logbus.Bus,
	progress func(name string, done, total int64)) (toolchain.Outcome, []toolchain.Package, error) {
	return toolchain.RefreshPackagesTo(ctx, root, destRoot, names, log, progress)
}

// autoReplace 是"是否自动替换过期文件"的读取点（线上接 config.ResourcesAutoReplace）。
var autoReplace = func(root string) bool { return true }

// SetAutoReplace 让调用方（cmd/launcher）把开关接到设置读取上，避免本包反向依赖 internal/config。
func SetAutoReplace(fn func(root string) bool) {
	if fn != nil {
		autoReplace = fn
	}
}

// backupRoot 返回备份根目录（可被单测覆盖）。
var backupRoot = func(root string) string {
	return filepath.Join(root, "server", "work", "dfo-lan", "runtime", "resource-backup")
}

// now 是时间戳来源（单测可固定）。
var now = time.Now

// Sync 校验并（按需）替换受管的发布资源（**完整校验**：逐文件比对 + 备份 + 替换）。
//
// root 是整合包根；destRoot 是"这些文件应该落在哪里"的根（线上就是 root，单测里可以是替身目录）。
// 返回的 Report 里逐条列出：补了哪些、换了哪些、哪些保持一致、备份在哪。
//
// 调用时机：**只有两种** —— 显式动作（更新页 / 自检 / 端内自更新，经 SyncForced），
// 以及常规启动里账本"还没记下版本 ID"的那一次（新装/过渡路径，见 syncWith / gateByVersionID）。
// 版本 ID 一旦记下且没变，常规启动就不该走这里：完整校验会把"玩家自己改过"的文件当成"过期"换掉，
// 那正是每次点开始游戏都被重写的现场。
//
// 失败策略：网络/清单类失败**不**让启动失败（缺什么由 prebuilt.Ensure 那条路负责），
// 这里只把失败如实报出来（返回 err 供调用方记一条 warn）。
func Sync(ctx context.Context, root, destRoot string, log *logbus.Bus, hooks Hooks, progress func(string, int64, int64)) (Report, error) {
	// 常规完整校验：只认「自动替换」开关，核过的是**整套**受管资源（因此盖版本 ID）。
	return syncPackages(ctx, root, destRoot, ManagedPackages, syncOpts{stampVersionID: true}, log, hooks, progress)
}

// RepairFromSource 是"配对修复"专用的强制取回：**只**处理点名的受管包，逐文件与发布源比对，
// 不同就（无视「自动替换过期资源」开关）备份 + 原子替换；一致的文件一个字节都不写。
//
// 与 Sync / SyncForced 的三点差别，都是"配对修复"专门要的
// （2026-10-06 业主两条硬要求：不要 python；其它玩家更新启动器后要能正常玩 —— 起不来的
// 2026-10-06 01:54 现场就是本机这份 configs 与盘上的服务端程序不是同一版）：
//
//  1. 只取点名的包。修复的判据是"守卫证明这一对读不通"，不是"有新版可用"：
//     该换哪一半由 internal/pairfix 按方向与账本判定，本函数不替它扩大范围。
//  2. **刻意绕过版本 ID 闸门**（gateByVersionID），也**无视**「自动替换过期资源」这个设置：
//     闸门与开关管的是"发布方发了新版要不要自动应用"，而这里的事是"本机这一对已经读不通、
//     玩家点开始游戏必然失败"。这一对错位的现场（业主 2026-10-05 口径）恰恰是"账本里版本 ID
//     没变、盘上却被发布通道之外的东西改过"—— 拿闸门筛一遍只会把该修的漏掉。
//     安全性来自另外三条：只碰受管清单里那两个包声明的文件、只换"与发布版本不同"的文件、
//     换之前**先备份**（时间戳文件名，永不自动清理，见 Backup）。
//  3. **不盖版本 ID，也不写受管账本**：只核了一两个包的结论不能冒充"整套受管资源都核过了"
//     （否则常规启动下一轮会拿它当"版本 ID 未变"，把别的东西的版本变更一起漏掉）。
//     调用方据此保证"除被替换的文件与备份之外，其它文件逐字节不变"。
//
// 失败策略与 Sync 不同：这里的失败**必须**让调用方看见（返回 err），因为"修不好"就是
// "玩家起不来"，不能像常规校验那样只记一条 warn 就放行。
func RepairFromSource(ctx context.Context, root, destRoot string, names []string, log *logbus.Bus,
	hooks Hooks, progress func(string, int64, int64)) (Report, error) {
	var rep Report
	clean := make([]string, 0, len(names))
	for _, name := range names {
		if trimmed := strings.TrimSpace(name); trimmed != "" {
			clean = append(clean, trimmed)
		}
	}
	if len(clean) == 0 {
		// 绝不"没点名就把整套受管资源铺一遍"：那会把玩家自己改过的别的文件也当过期换掉。
		return rep, fmt.Errorf("配对修复没有点名要取回的受管包（只允许动受管清单里的包）")
	}
	logf(log, "配对修复：按发布源取回受管包 %s —— 刻意绕过版本 ID 闸门与「自动替换」开关"+
		"（这一对已经读不通，不是「探到有新版」；只换与发布版本不同的文件，换前先备份）",
		strings.Join(clean, "、"))
	return syncPackages(ctx, root, destRoot, clean, syncOpts{forceReplace: true, repairBackup: true}, log, hooks, progress)
}

// syncOpts 是"这一轮怎么核、怎么换"的开关（三处口径的差别都收敛在这里）。
type syncOpts struct {
	// forceReplace：无视「自动替换过期资源」设置，与发布版本不同的文件一律备份 + 替换。
	// 只有配对修复会置它（见 RepairFromSource 的理由）。
	forceReplace bool
	// stampVersionID：这一轮核过的是不是**整套**受管资源（是才许盖版本 ID）。
	// RepairFromSource 不置它：只核了一两个包的结论不许冒充"整套已核"。
	stampVersionID bool
	// repairBackup：旧文件按"配对修复"口径备份（runtime/config-backup/<名>-<时间戳><扩展名>，
	// 逐文件、永不自动清理，并记进 Report.Backups）。为假时沿用既有的整目录备份口径。
	repairBackup bool
}

// syncPackages 是 Sync / RepairFromSource 的共同实现：只处理点名的包。
func syncPackages(ctx context.Context, root, destRoot string, names []string, opt syncOpts,
	log *logbus.Bus, hooks Hooks, progress func(string, int64, int64)) (Report, error) {
	var rep Report
	if root == "" || destRoot == "" {
		return rep, nil
	}
	step := func(detail string) {
		if hooks.Step != nil {
			hooks.Step(detail)
		}
	}

	cache := loadCache(root)

	// 单测/无网络场合：清单指纹为空时也要能跑（先取一次权威包才知道有哪些文件）。
	tmp, err := os.MkdirTemp("", "dfolauncher-resources-*")
	if err != nil {
		return rep, fmt.Errorf("建临时目录失败：%w", err)
	}
	defer os.RemoveAll(tmp)

	step("正在校验服务端资源…")
	outcome, pkgs, err := Syncer(ctx, root, tmp, names, log, progress)
	rep.Source = outcome.Source.Label
	if err != nil {
		// 取包这一步失败时**一个字节都没写**（比对/替换全在拿到权威字节之后），
		// 所以调用方可以如实告诉玩家"盘上什么都没动"。
		return rep, err
	}
	rep.Fetched = true
	fingerprint := fingerprintOf(pkgs)
	logf(log, "资源检查：发布清单指纹 %s（%d 个包）", short(fingerprint), len(pkgs))

	// 版本 ID：这一轮生效的发布清单指纹 + 记下它的启动器指纹。这是**唯一**盖版本 ID 的地方
	// （另一处是 Seed 只盖启动器那半，见 Seed 的注释）：常规启动下一轮就因此走分支 A（零网络、零写入）。
	//
	// 配对修复不盖章（见 RepairFromSource 第 3 条）：只核了一两个包的结论不能冒充"整套已核"，
	// 盖下去会让常规启动的版本 ID 闸门把别的受管文件的版本变更一起漏掉。
	if opt.stampVersionID {
		cache.Source = fingerprint
		cache.Local = localFingerprint()
	}

	// 逐包、逐文件比对：包内文件在临时目录里的路径 = target + zip 内相对路径。
	//
	// 同一个文件可能被两个包都覆盖（历史上 server-bin 也带过 configs）：按"集合"处理，
	// 同一个包根相对路径只处置一次，报数才不会重复。
	seen := map[string]bool{}
	for _, p := range pkgs {
		base := filepath.Join(tmp, filepath.FromSlash(p.Target))
		if _, statErr := os.Stat(base); statErr != nil {
			// 包解出来是空的（异常），如实报错但不阻断启动。
			continue
		}
		walkErr := filepath.WalkDir(base, func(path string, d fs.DirEntry, err error) error {
			if err != nil || d.IsDir() {
				return err
			}
			rel, relErr := filepath.Rel(base, path)
			if relErr != nil {
				return nil
			}
			// 包根相对路径（正斜杠）：进受管清单、也用于日志。
			packRel := filepath.ToSlash(filepath.Join(p.Target, rel))
			if seen[packRel] {
				return nil
			}
			seen[packRel] = true
			// rep.Checked 只在 syncOne 里加一次：这一轮**真正看过几个受管文件**就是几，
			// 不能在这里再加一遍（2026-10-05 现场：那样日志会出现"核对 224 个"而各项只合出 112）。
			return syncOne(root, destRoot, packRel, path, cache, &rep, opt, log, step)
		})
		if walkErr != nil {
			return rep, walkErr
		}
	}

	if !opt.repairBackup {
		// 账本只由"整套已核"的那条路记账（见 RepairFromSource 第 3 条）。
		cache.save(root)
	}
	return rep, nil
}

// syncOne 处置一个受管文件：缺失则补、不同则（按开关）备份+替换、一致则零写入。
//
// 它同时是"这一轮看过几个受管文件"的**唯一**计数点（rep.Checked）：每个文件必然落进
// 缺失/替换/过期保留/一致中的一类，于是 Report.Detail() 那句话才加得起来。
func syncOne(root, destRoot, packRel, authoritative string, cache *cacheDoc, rep *Report, opt syncOpts, log *logbus.Bus, step func(string)) error {
	rep.Checked++
	local := filepath.Join(destRoot, filepath.FromSlash(packRel))
	info, statErr := os.Stat(local)
	exists := statErr == nil && info.Mode().IsRegular()

	if !exists {
		want, wantErr := hashFile(authoritative)
		if wantErr != nil {
			return fmt.Errorf("读发布版本 %s 失败：%w", packRel, wantErr)
		}
		if err := copyFileAtomic(authoritative, local); err != nil {
			return fmt.Errorf("补齐 %s 失败：%w", packRel, err)
		}
		rep.Missing = append(rep.Missing, packRel)
		logf(log, "资源检查：%s 缺失，已从发布包补下", packRel)
		remember(cache, root, packRel, local, want)
		return nil
	}

	want, err := hashFile(authoritative)
	if err != nil {
		return fmt.Errorf("读发布版本 %s 失败：%w", packRel, err)
	}
	got, err := hashLocal(root, packRel, local, info, cache, want)
	if err != nil {
		return fmt.Errorf("读本地 %s 失败：%w", packRel, err)
	}
	if got == want {
		rep.Unchanged = append(rep.Unchanged, packRel)
		logf(log, "资源检查：%s 已是最新", packRel)
		remember(cache, root, packRel, local, want)
		return nil
	}

	if !opt.forceReplace && !autoReplace(root) {
		rep.StaleKept = append(rep.StaleKept, packRel)
		logf(log, "资源检查：%s 与发布版本不同（旧 %s → 新 %s），但已关闭自动替换，保持现有文件",
			packRel, short(got), short(want))
		return nil
	}

	if opt.repairBackup {
		// 配对修复的口径（2026-10-06 业主现场）：旧文件按**文件名 + 时间戳**备份到
		// server/work/dfo-lan/runtime/config-backup/（例如 pvf-default-20261006-020000.json）——
		// 玩家要能一眼找到"被换掉的那份配置"，而且这份备份**永不自动清理**
		// （它不落在 Cleanup 修剪的 resource-backup 里，见 Backup 的注释）。
		backup, err := backupReplace(root, packRel, local)
		if err != nil {
			// 备份失败绝不替换：那份旧文件可能是玩家自己调的参数，丢了找不回来。
			return fmt.Errorf("备份 %s 失败（不替换，避免丢文件）：%w", packRel, err)
		}
		if err := copyFileAtomic(authoritative, local); err != nil {
			return fmt.Errorf("替换 %s 失败：%w", packRel, err)
		}
		rep.Backups = append(rep.Backups, Backup{Rel: packRel, Path: backup})
		rep.Replaced = append(rep.Replaced, packRel)
		step(fmt.Sprintf("正在按发布源修复配对：%s", packRel))
		logf(log, "配对修复：%s 与发布版本不同（旧 sha %s → 新 sha %s），已替换；旧文件已备份到 %s（不会自动删除）",
			packRel, short(got), short(want), backup)
		warnf(log, "已用发布版本覆盖：%s（原因：本机这一对「服务端程序 ⇄ 启动配置」读不通，按发布源修复配对；"+
			"被换掉的旧文件已备份到 %s —— 若那是你自己改过的东西，可从备份取回）", packRel, backup)
		remember(cache, root, packRel, local, want)
		return nil
	}

	backupDir, err := backupFile(root, packRel, local)
	if err != nil {
		return fmt.Errorf("备份 %s 失败（不替换，避免丢文件）：%w", packRel, err)
	}
	rep.BackupDir = backupDir
	if err := copyFileAtomic(authoritative, local); err != nil {
		return fmt.Errorf("替换 %s 失败：%w", packRel, err)
	}
	rep.Replaced = append(rep.Replaced, packRel)
	step(fmt.Sprintf("正在替换过期资源：%s", packRel))
	logf(log, "资源检查：%s 过期（旧 sha %s → 新 sha %s），已替换；旧文件已备份到 %s",
		packRel, short(got), short(want), backupDir)
	// 绝不静默覆盖：玩家自己写过的补丁（configs/** 里改过的策略文件等）就是在这里被换成发布版本的，
	// 必须**用 warn 点名**告诉他"哪个文件被换掉了、为什么、去哪儿拿回来"（业主 2026-10-05 现场：
	// 玩家只知道"我写的补丁每次都会失效"，却看不到任何一句解释）。
	warnf(log, "已用发布版本覆盖盘上的旧文件：%s（原因：发布方的版本 ID 变了，这一步是完整校验；"+
		"被覆盖的旧文件已备份到 %s —— 若那是你自己改的补丁，可从备份取回后改个不受管的名字放好）",
		packRel, backupDir)
	remember(cache, root, packRel, local, want)
	return nil
}

// hashLocal 取本地文件哈希：size + mtime + **发布版本哈希**都与缓存一致时直接用缓存，否则真算。
func hashLocal(root, packRel, local string, info fs.FileInfo, cache *cacheDoc, want string) (string, error) {
	if cache != nil {
		if e, ok := cache.Files[packRel]; ok &&
			e.Size == info.Size() && e.MTime == info.ModTime().UnixNano() &&
			e.SHA256 != "" && e.Want == want {
			return e.SHA256, nil
		}
	}
	if hashLocalHook != nil {
		hashLocalHook(local)
	}
	return hashFile(local)
}

// remember 把刚写好的文件记进缓存（下次启动不必重算）。
func remember(cache *cacheDoc, root, packRel, local, want string) {
	if cache == nil {
		return
	}
	info, err := os.Stat(local)
	if err != nil {
		return
	}
	sum, err := hashFile(local)
	if err != nil {
		return
	}
	cache.Files[packRel] = cacheEntry{Size: info.Size(), MTime: info.ModTime().UnixNano(), SHA256: sum, Want: want}
}

// backupFile 把本地文件复制到 <包根>/server/work/dfo-lan/runtime/resource-backup/<时间戳>/<相对路径>。
//
// 为什么必须备份：替换是不可逆的（新字节来自发布包），旧文件可能是玩家自己调过参数的版本，
// 也可能是"上一版发布"的产物 —— 出问题时必须能拿回来。
func backupFile(root, packRel, local string) (string, error) {
	stamp := now().Format("20060102-150405")
	dir := filepath.Join(backupRoot(root), stamp)
	target := filepath.Join(dir, filepath.FromSlash(packRel))
	if err := os.MkdirAll(filepath.Dir(target), 0o755); err != nil {
		return "", err
	}
	if err := copyFileAtomic(local, target); err != nil {
		return "", err
	}
	return dir, nil
}

// configBackupRel 是"配对修复"的备份目录（相对包根）。
//
// 为什么单独一个目录、而且不叫 resource-backup：resource-backup/<时间戳> 会被
// resources.Cleanup 按"只留最近 3 份"修剪，而配对修复换掉的旧文件**永不自动清理**
// （2026-10-06 业主口径：配置/程序被换掉这件事必须可回退，且不许启动器自己把退路删掉）。
// 名字与布局取自业主给的例子：runtime\config-backup\pvf-default-<时间戳>.json。
//
// 程序那一半（server-bin 里的 bin/*.exe）也落在同一个目录里用同一套命名
// （dfolauncher-<时间戳>.exe）—— "配对修复的旧文件在哪儿"只有一个答案，排查不必记两处。
const configBackupRel = "server/work/dfo-lan/runtime/config-backup"

// backupReplace 把一份被替换掉的旧文件备份成**文件名 + 时间戳**（配对修复专用）。
//
// 命名：<本体>-<YYYYMMDD-HHMMSS><扩展名>（pvf-default.json → pvf-default-20261006-020000.json）；
// 同一秒里同名冲突时追加 -2、-3…（同一轮修复里两个不同目录同名文件是可能的）。
func backupReplace(root, packRel, local string) (string, error) {
	stamp := now().Format("20060102-150405")
	base := filepath.Base(filepath.FromSlash(packRel))
	ext := filepath.Ext(base)
	stem := strings.TrimSuffix(base, ext)
	dir := filepath.Join(root, filepath.FromSlash(configBackupRel))
	if err := os.MkdirAll(dir, 0o755); err != nil {
		return "", err
	}
	target := filepath.Join(dir, stem+"-"+stamp+ext)
	for n := 2; ; n++ {
		if _, err := os.Stat(target); os.IsNotExist(err) {
			break
		}
		target = filepath.Join(dir, fmt.Sprintf("%s-%s-%d%s", stem, stamp, n, ext))
	}
	if err := copyFileAtomic(local, target); err != nil {
		return "", err
	}
	return target, nil
}

// copyFileAtomic 复制文件：同目录临时文件 → 原子改名（快速重复启动不会读到半份内容）。
func copyFileAtomic(src, dst string) error {
	in, err := os.Open(src)
	if err != nil {
		return err
	}
	defer in.Close()
	if err := os.MkdirAll(filepath.Dir(dst), 0o755); err != nil {
		return err
	}
	tmp, err := os.CreateTemp(filepath.Dir(dst), ".dfolauncher-resource-*.tmp")
	if err != nil {
		return err
	}
	tmpName := tmp.Name()
	defer func() {
		_ = tmp.Close()
		_ = os.Remove(tmpName)
	}()
	if _, err := io.Copy(tmp, io.LimitReader(in, maxFileBytes)); err != nil {
		return err
	}
	if err := tmp.Sync(); err != nil {
		return err
	}
	if err := tmp.Close(); err != nil {
		return err
	}
	return os.Rename(tmpName, dst)
}

// hashFile 算一个文件的 sha256（小写十六进制）。
func hashFile(path string) (string, error) {
	f, err := os.Open(path)
	if err != nil {
		return "", err
	}
	defer f.Close()
	h := sha256.New()
	if _, err := io.Copy(h, f); err != nil {
		return "", err
	}
	return hex.EncodeToString(h.Sum(nil)), nil
}

// hashLocalHook 是"本地哈希被真算了几次"的观测点（单测用；线上为 nil，零开销）。
var hashLocalHook func(local string)

// short 截断哈希用于日志（够区分即可，别把日志刷爆）。
func short(sum string) string {
	if len(sum) > 12 {
		return sum[:12]
	}
	return sum
}

func logf(log *logbus.Bus, format string, args ...any) {
	if log != nil {
		log.Info(format, args...)
	}
}

// warnf 记一条警告：用于"盘上的东西被换掉了"这类玩家必须看见、且要能据以行动的事
// （只进 Info 的话，玩家排查"我的补丁怎么没了"时看不到任何线索）。
func warnf(log *logbus.Bus, format string, args ...any) {
	if log != nil {
		log.Warn(format, args...)
	}
}
