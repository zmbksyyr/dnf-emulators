package toolchain

// 分片拼装：发布源上的大包（如依赖缓存 tools-gopath-mod.zip，65,731,473 B）单次 git push 会被
// 远端断开（send-pack: unexpected disconnect while reading sideband packet），于是仓库里只存它的
// 分片 <url>.part01、<url>.part02 …，成品不入库。启动器必须自己把分片拼回整包并按清单校验 ——
// 否则玩家端点「从源码编译」就永远缺依赖缓存（这一步本来是为了断网可编译）。
//
// 语义照抄发布源的参考实现 scripts/assemble-gopath-mod.ps1：
//   - 名称：<url>.part01、<url>.part02 …（两位补零），硬上限 16 片；
//   - 顺序：按名称顺序拼接（part02 在 part01 之后）；
//   - 校验：总字节数 == 清单 size、sha256 == 清单 sha256，任一条不符都报期望/实际；
//   - 幂等：目标已存在且与清单一致时零写入（参考实现"已就绪（size+sha256 一致）则直接返回 0"）；
//   - 原子：先拼到 <dest>.assembling，校验通过才改名到 dest —— 中断/半途放弃的尝试绝不在盘上
//     留下一个"看起来已就绪"的半成品（那是这类缓存最恶心的故障：下次 stat 到就以为备齐了）。
//
// 并发与断点（2026-10-05 业主口径「并发和断点可以做」）：
//   - 并发取片（shardConcurrency，默认 3）。现场形态（业主真机日志：`整包取不到（HTTP 404），
//     改按分片拼装…` 之后只出一行 `part01`，一片要等好几分钟）是 4 片 × 16 MiB、源在海外，
//     顺次取完就是十几分钟。改成有界并发后是"先单独取第一片量出单片长度 → 按还缺多少字节算出
//     至少还要几片 → 一次并发取走"，4 片压在两轮里；**拼接仍严格按名称顺序**（shardsInto），
//     所以拼出来的字节与改前逐片顺取的结果逐字节相同。
//   - 断点续传。盘上的残留一律复用，命名沿用既有约定：完整片 <dest>.shardNN（改前就在用），
//     半截片 <dest>.shardNN.part（与 update.Downloader.Fetch 的 .part 约定同源），请求带
//     `Range: bytes=<have>-` 接着写。所以**退出启动器再进来不会从零开始**（业主那次是跨国取 64 MB，
//     重来一遍很贵）；服务端不认 Range（回 200 全量）时那一片干净重下，绝不把新旧字节拼在一起。
//   - 陈旧残留：单片比整包还大、残留合计比整包还大（发布方换过 size/sha256 就是这个形态）、
//     或拼出来的东西过不了清单校验 ⇒ 丢掉重来。清单校验始终是唯一权威：旧的半截字节永远进不了
//     "已就绪"，也永远不会被解压。
//
// 位置与边界：本文件是**取一个命名包**的唯一实现处（install 调它）。分片的字节可能来自两个地方，
// 但拼装/校验/落位只有这一份实现（shardsInto）：
//   - 网络：<url>.partNN 下载后拼接（fetchShards，见 install 的网络路径）；
//   - 本地：整合包内随包放的 <清单 url>.partNN 就地拼接（localShardsInto，见 local.go ——
//     业主「包就在盘上就该自动解压」那条口径，一个字节都不下载）。
//
// 两条路都只在 ensure/build 这些**显式**路径上被调用，「开始游戏」那条路不进这里
// （由 internal/prebuilt 与 internal/buildenv 的源码级守门测试钉住）。

import (
	"context"
	"errors"
	"fmt"
	"io"
	"net/http"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"sync"

	"dfolauncher/internal/logbus"
	"dfolauncher/internal/update"
)

// shardMax 是分片数的硬上限（两位补零：.part01 … .part16）。
//
// 为什么要有上限：分片编号是发布方与启动器之间的约定，约定一旦写错（或源上多出一个 .partNN），
// 没有上限就会一直试下去 —— 玩家看到的是一条永远不动的进度条，而不是一句可行动的报错。
const shardMax = 16

// shardConcurrency 是同时取几片的上限（并发度的**唯一**旋钮）。
//
// 为什么是 3：现场就是 4 片、源在海外，3 路并发把 4 片压成"探路 1 片 + 齐发 3 片"两轮（省掉一半
// 以上的等待），又不至于把源或中间层打成限流（并发越高越容易被按 IP 限）。
// 做成变量而不是常量，是为了让测试用**小的**替身源就能钉住"在飞请求 > 1 且 ≤ 上限"，
// 不必造 64 MiB 的夹具（并发依据是"实测的单片长度"，与片的绝对大小无关）。
var shardConcurrency = 3

// shardPart 返回第 i 片的编号后缀（1 → ".part01"）。
func shardPart(i int) string { return fmt.Sprintf(".part%02d", i) }

// shardPath 返回第 i 片在盘上的路径：<dest>.shardNN。
//
// 命名是**改前就有**的那一套（装配层与取片层共用它，测试也照着它断言），断点续传文件则是
// 下载器的既有约定：该路径 + ".part"。刻意不另起一套"续传专用"命名 —— 两套命名并存意味着
// "哪一份才是续传起点"要靠读代码才知道，而这正是断点续传最容易出错的地方。
func shardPath(dest string, i int) string { return dest + fmt.Sprintf(".shard%02d", i) }

// fetchPackage 把清单里的这个包取到 dest，返回用到的分片数（0 = 走的是整包）。
//
// 为什么分片放在这里、而不是每个调用点各写一遍：install 是四条路（ensure / EnsurePackages /
// EnsurePackagesForce / RefreshPackagesTo）共用的取包实现，分片语义只写一遍，才不会出现
// "这条路支持分片、那条路还只认整包"的漂移。
func fetchPackage(ctx context.Context, d *update.Downloader, url, dest string, p Package,
	log *logbus.Bus, progress func(name string, done, total int64)) (int, error) {

	// 幂等：目标已就绪且与清单一致（size+sha256）就直接用，一个字节都不重下 ——
	// 连点两次「补齐」、或上一轮拼好但解压前被打断，都以这里收场。
	if packageReady(dest, p) {
		logf(log, "%s 已在盘上且与清单一致，无需重新拼装", p.Name)
		return 0, nil
	}
	if progress != nil {
		d.Progress = func(done, total int64) { progress(p.Name, done, total) }
	}
	// 整包优先：源上放着一整个 zip 就走既有那条（update.Downloader.Fetch 本身就带
	// `<dest>.part` 断点续传，这一条没变）。取不到才退到分片。
	wholeErr := d.Fetch(ctx, url, dest, p.SHA256, p.Size)
	if wholeErr == nil {
		return 0, nil
	}
	logf(log, "%s 整包取不到（%v），改按分片拼装…", p.Name, wholeErr)
	used, shardErr := fetchShards(ctx, d, url, dest, p, log, progress)
	if shardErr == nil {
		logf(log, "%s 由 %d 个分片拼装并通过校验", p.Name, used)
		return used, nil
	}
	if used == 0 {
		// 连 .part01 都没有 = 这个源上根本没放分片。"分片也取不到"是中间步骤的说法，
		// 拿它盖住真原因会让回退判据（HTTP 404 / 校验 / 网络）与玩家的下一步都指错方向。
		logf(log, "%s 没有可用的分片（%v），按整包失败处理", p.Name, shardErr)
		return 0, wholeErr
	}
	// 分片不全、或拼装结果与清单不符：把整包失败的原因一起带上（原因与回退分类都不丢）。
	return used, fmt.Errorf("整包取不到（%w），分片拼装也失败（用了 %d 片）：%w", wholeErr, used, shardErr)
}

// shardGet 把第 i 片写到 dst，并被告知"这一片之前已经拼了多少字节"（进度要用整包口径）。
//
// 抽成函数类型是为了让**两种来源共用同一份拼装逻辑**：网络取片（fetchShards，真下载、带进度）
// 与本地取片（localShardsInto，从整合包内拷一份、零网络）。命名/顺序/上限/校验/原子落位
// 只在下面的 shardsInto 里写一遍 —— 否则"分片这条路"很快就会出现网络版与本地版的漂移。
type shardGet func(ctx context.Context, i int, written int64, dst string) error

// fetchShards 按 <url>.partNN 的名称顺序取片、拼接、校验，成功则把产物原子落位到 dest。
// 返回成功拼上的片数（调用方据此区分"没有分片"与"分片不全"）。
//
// "取"是并发的（shardSession：有界、可续传），"拼"仍是名称顺序（shardsInto）——
// 两件事分开，才不会为了并发把"按名称顺序拼装"这条约定弄丢。
func fetchShards(ctx context.Context, d *update.Downloader, url, dest string, p Package,
	log *logbus.Bus, progress func(name string, done, total int64)) (int, error) {

	// 下面那一轮"丢掉旧残留重来"会让第二遍的进度从头开始：套一层"只增不减"，
	// 兑现既有口径（分片按整包口径累计，进度条不回跳）。
	progress = monotonicProgress(progress)
	used, reused, err := shardPass(ctx, d, url, dest, p, log, progress)
	if err == nil {
		return used, nil
	}
	// 只有"盘上的旧分片参与过本轮"时才值得丢掉重来：否则失败来自源本身（404 / 断网），
	// 重来一遍只是把同一份字节再下一遍。
	var bad verifyFailed
	if !reused || ctx.Err() != nil || !errors.As(err, &bad) {
		return used, err
	}
	// 拼装产物与清单不符 + 本轮用过盘上的分片 ⇒ 极可能是**旧清单**留下的片（发布方换过
	// size/sha256 就是这形态）。丢掉盘上全部分片残留，按源上的原样字节干净重来一次；
	// 校验标准一点没放宽 —— 第二遍仍然不过，就把第二遍的报错原样交出去（期望/实际都在里面）。
	warnf(log, "%s 的分片拼装结果与清单不符，丢掉盘上的分片残留重新取一遍（可能是旧版本的残留）", p.Name)
	removeShards(dest)
	used2, _, err2 := shardPass(ctx, d, url, dest, p, log, progress)
	if err2 != nil {
		return used2, err2
	}
	return used2, nil
}

// shardPass 跑一轮"取片 + 拼装"（= 一个 shardSession 的生命周期），并报告本轮是否用过盘上残留。
func shardPass(ctx context.Context, d *update.Downloader, url, dest string, p Package,
	log *logbus.Bus, progress func(name string, done, total int64)) (int, bool, error) {

	s := newShardSession(ctx, d, url, dest, p, log, progress)
	defer s.close()
	used, err := shardsInto(ctx, dest, p, log, s.get, shardCleanup{keepPartial: true, stop: s.close})
	// 先收干净（取消还没完成的后台取片并等它们退出）再读任务状态：reusedAny 读的是各任务
	// 写下的字段，必须在它们都停下之后读。shardsInto 的两条收尾路径已经停过一次，
	// 这里再调一次是幂等的，同时兜住它半路 return（建文件失败之类）没来得及停的情形。
	s.close()
	return used, s.reusedAny(), err
}

// localShardsInto 从整合包内的 <清单 url>.partNN 就地拼装（零网络）。
//
// 与网络那条路共用 shardsInto：同样的名称顺序、同样的硬上限、同样的"总字节 == 清单 size 且
// sha256 == 清单 sha256"、同样的失败不留半成品。local 是清单 url 指到的本地文件路径。
func localShardsInto(ctx context.Context, local, dest string, p Package, log *logbus.Bus) (int, error) {
	// 零值的 shardCleanup = 失败不留残留、不用等后台任务（本地这条路的 get 是同步拷贝）。
	return shardsInto(ctx, dest, p, log, localShardGet(local), shardCleanup{})
}

// shardCleanup 决定拼装结束之后怎么收尾（两种来源的唯一差别之一，另一个是 get）。
type shardCleanup struct {
	// keepPartial：**失败**时是否把盘上的分片残留留着。
	// 网络那条路要留 —— 完整片与半截片都是下一轮的断点续传起点（跨国取 64 MB，重来一次很贵）；
	// 本地那条路不留 —— 那只是从整合包内拷出来的副本。
	keepPartial bool
	// stop：动盘清理之前调用一次（可为 nil）。网络那条路用它取消并**等停**所有后台取片：
	// 否则后台任务可能正写着我们马上要删的那个文件（Windows 上删除会失败、留下说不清的残留）。
	stop func()
}

// shardsInto 是分片拼装**唯一**的实现：取片（get）→ 按名称顺序拼接 → 按清单 size+sha256 校验
// → 原子改名落位。网络与本地两种来源只差一个 get 与一个 cleanup。
//
// 成功时两条路都收干净：拼装产物已按清单校验并落位，分片残留再无用处，留着只会让下一轮
// 误以为"盘上还有旧片"。
func shardsInto(ctx context.Context, dest string, p Package, log *logbus.Bus, get shardGet,
	cleanup shardCleanup) (int, error) {

	tmp := dest + ".assembling"
	// 上一轮中断留下的半成品先丢掉：接着往后写会让总字节数莫名其妙地多出来，拼出来的东西
	// 既无从校验，也说不清是哪一轮的残留。
	removeTemp(tmp)
	if err := os.MkdirAll(filepath.Dir(dest), 0o755); err != nil {
		return 0, err
	}
	out, err := os.OpenFile(tmp, os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0o644)
	if err != nil {
		return 0, fmt.Errorf("无法创建拼装临时文件：%w", err)
	}
	used, assembleErr := assembleShards(ctx, out, dest, p, log, get)
	if cerr := out.Close(); assembleErr == nil && cerr != nil {
		assembleErr = cerr
	}
	if assembleErr != nil {
		removeTemp(tmp)
		if cleanup.stop != nil {
			cleanup.stop() // 先让后台取片停下来，再动它们正在写的文件
		}
		if !cleanup.keepPartial {
			removeShards(dest)
		}
		return used, assembleErr
	}
	// 写全之后才做"与清单一致"的最终校验：边下边校验会让失败路径更绕，也不便给出期望/实际。
	st, err := os.Stat(tmp)
	if err != nil {
		removeTemp(tmp)
		return used, err
	}
	if p.Size > 0 && st.Size() != p.Size {
		removeTemp(tmp)
		return used, verifyFailed{fmt.Errorf("包 %s 的分片拼装结果大小不符（期望 %d 字节，实际 %d 字节；用了 %d 片）",
			p.Name, p.Size, st.Size(), used)}
	}
	if p.SHA256 != "" {
		got, err := update.FileSHA256(tmp)
		if err != nil {
			removeTemp(tmp)
			return used, err
		}
		if !strings.EqualFold(got, p.SHA256) {
			removeTemp(tmp)
			return used, verifyFailed{fmt.Errorf("包 %s 的分片拼装结果校验失败：sha256 与清单不符（用了 %d 片）\n  期望 %s\n  实际 %s",
				p.Name, used, p.SHA256, got)}
		}
	}
	if err := os.Rename(tmp, dest); err != nil {
		removeTemp(tmp)
		return used, fmt.Errorf("拼装结果落位失败：%w", err)
	}
	// 成了：先停下所有后台取片，再把本轮取下来的分片（与续传文件）全部收掉。
	if cleanup.stop != nil {
		cleanup.stop()
	}
	removeShards(dest)
	return used, nil
}

// assembleShards 按名称顺序把分片写进 out，返回拼上的片数。
//
// 它不知道字节是从网络来的还是从整合包内拷来的（那是 get 的事），只管分片语义本身：
// 名称顺序、硬上限、清单 size 是权威（凑够就停）。
// 它**也不删**分片文件：留下与收掉的决定权在 shardsInto（成功收干净、失败按 shardCleanup），
// 否则并发取片的后台任务会在文件被删之后接着写。
func assembleShards(ctx context.Context, out *os.File, dest string, p Package,
	log *logbus.Bus, get shardGet) (int, error) {

	var written int64
	used := 0
	for i := 1; i <= shardMax; i++ {
		if err := ctx.Err(); err != nil {
			return used, err
		}
		shardTmp := shardPath(dest, i)
		if err := get(ctx, i, written, shardTmp); err != nil {
			// 取不到就停：继续试下一片既多打无用请求，报错也说不清"到底缺哪一片"。
			// 盘上的半截片留不留不在这里决定（见 shardCleanup.keepPartial）。
			return used, missingShardError(p, used, written, i, err)
		}
		n, err := appendFile(out, shardTmp)
		if err != nil {
			return used, fmt.Errorf("拼接 %s 的第 %d 片失败：%w", p.Name, i, err)
		}
		written += n
		used++
		logf(log, "  + %s（%d 字节）", p.URL+shardPart(i), n)
		if p.Size > 0 && written >= p.Size {
			// 清单 size 是权威口径：已经够了就不再往下试（发布方换了片数也不会多取）。
			return used, nil
		}
	}
	// 到上限还没凑够 → 防呆收场，绝不无限试下去。
	if p.Size > 0 {
		return used, fmt.Errorf("包 %s 的分片超过上限 %d 片（已取 %d 片共 %d 字节，清单要求 %d 字节）",
			p.Name, shardMax, used, written, p.Size)
	}
	return used, nil
}

// missingShardError 是"分片取到一半断了"的明确报错：点名包、已取到几片/多少字节、
// 下一片叫什么、以及取不到它的原始原因（回退分类要看它）。
func missingShardError(p Package, used int, written int64, next int, cause error) error {
	return fmt.Errorf("包 %s 的分片不完整：已按名称顺序取到 %d 片（%d 字节，清单要求 %d 字节），下一片 %s 取不到（%w）",
		p.Name, used, written, p.Size, p.URL+shardPart(next), cause)
}

// verifyFailed 标记"拼装产物与清单不符"（大小/哈希）这类失败。
//
// 单独成类型是为了让 fetchShards 能区分"源上的字节不对"与"某一取不到"：只有前者才值得
// "丢掉盘上的旧分片再来一遍"。报文与改前逐字一致（调用方与测试都按它判断）。
type verifyFailed struct{ err error }

func (e verifyFailed) Error() string { return e.err.Error() }
func (e verifyFailed) Unwrap() error { return e.err }

// shardJob 是"取第 i 片"的一次后台任务：done 关闭即表示有结论，err 为 nil 表示这一片已经
// **完整**落在 shardPath(i) 上（可以拼装了）。
type shardJob struct {
	done   chan struct{}
	err    error
	size   int64
	reused bool // 这一片里有字节来自盘上的残留（完整片直接采用 / 半截片续传）
}

// shardSession 负责"可续传、有界并发"地把分片取到 <dest>.shardNN。
//
// 它只做取字节这件事：名称顺序、硬上限、拼装、校验、原子落位仍在 shardsInto/assembleShards
// （那是分片语义的唯一实现）。装配层每要一片就调一次 get；session 在 get(i) 时顺带把
// "确实还需要"的后几片一起发出去，在飞请求数由 slots 卡住。
type shardSession struct {
	ctx    context.Context
	cancel context.CancelFunc
	d      *update.Downloader
	url    string
	dest   string
	p      Package
	log    *logbus.Bus
	prog   func(name string, done, total int64)
	bound  int
	slots  chan struct{}
	bg     sync.WaitGroup

	closeOnce sync.Once // close() 幂等：停一次就够，但绝不能漏停

	mu   sync.Mutex
	jobs map[int]*shardJob
	hint int64 // 已观测到的**完整片**长度（估算"至少还要几片"的依据）
	agg  int64 // 聚合进度（整包口径）
}

// newShardSession 造一个取片会话：认领盘上残留（断点），并把进度先推到一个"已经有多少"的位置。
func newShardSession(ctx context.Context, d *update.Downloader, url, dest string, p Package,
	log *logbus.Bus, progress func(name string, done, total int64)) *shardSession {

	bound := shardConcurrency
	if bound < 1 {
		bound = 1
	}
	if bound > shardMax {
		bound = shardMax
	}
	c, cancel := context.WithCancel(ctx)
	s := &shardSession{
		ctx: c, cancel: cancel, d: d, url: url, dest: dest, p: p, log: log, prog: progress,
		bound: bound, slots: make(chan struct{}, bound), jobs: map[int]*shardJob{},
	}
	s.claimLeftovers()
	// 进度按整包口径起步：盘上已经有的字节先算进去（跨国下载中断后重来，进度条从 0 开始
	// 会让人以为白下了）。
	if s.agg > 0 && s.prog != nil {
		s.prog(p.Name, s.agg, p.Size)
	}
	return s
}

// claimLeftovers 认领盘上上一轮留下的分片残留，并先用清单做一次"合不合理"的初筛。
//
// 两个只靠清单就能判死的形态（都是"旧残留"）：
//   - 某一**单片**比整包还大：本清单的片不可能是这样（旧版本残留、或被写坏的文件）；
//   - 所有残留**合计**比整包还大：它们不可能拼出这个包（发布方换过 size/sha256 就是这个形态）。
//
// 这两种一律丢掉：留着只会被当成续传起点拼进去，拼出来必然过不了校验，白等一场。
// 剩下的（完整片 + 半截片）就是"退出启动器再进来"的续传起点。
func (s *shardSession) claimLeftovers() {
	var total int64
	var dropped []string
	for i := 1; i <= shardMax; i++ {
		base := shardPath(s.dest, i)
		if n, ok := regularSize(base); ok {
			if s.tooBig(n) {
				dropped = append(dropped, fmt.Sprintf("%s（%d 字节）", filepath.Base(base), n))
				_ = os.Remove(base)
				// 同名半截片一并丢掉：它是同一个位置的字节，来源却是另一轮，跟着留没有意义。
				_ = os.Remove(base + ".part")
				continue
			}
			// 完整片的长度是"后续片长"的**上界**（发布方是定长切法），拿它估算能并发几片；
			// 半截片的长度只是下界，不能用（用了会把片数估多、多打无用请求）。
			if n > s.hint {
				s.hint = n
			}
			total += n
		}
		part := base + ".part"
		if n, ok := regularSize(part); ok {
			if s.tooBig(n) {
				dropped = append(dropped, fmt.Sprintf("%s（%d 字节）", filepath.Base(part), n))
				_ = os.Remove(part)
				continue
			}
			total += n
		}
	}
	if len(dropped) > 0 {
		logf(s.log, "  盘上的分片残留 %s 不合本清单口径（单片比整包还大：整包只有 %d 字节），丢掉",
			strings.Join(dropped, "、"), s.p.Size)
	}
	if s.p.Size > 0 && total > s.p.Size {
		logf(s.log, "  盘上的分片残留合计 %d 字节，超过清单的 %d 字节，按旧版本残留全部丢掉",
			total, s.p.Size)
		removeShards(s.dest)
		return
	}
	s.agg = total
}

// tooBig 报告 n 是否"比整包还大"（清单没给 size 时无从判断，一律不丢）。
func (s *shardSession) tooBig(n int64) bool { return s.p.Size > 0 && n > s.p.Size }

// get 是 shardGet 的网络实现：保证第 i 片**完整**落在 shardPath(i) 上。
//
// written 是装配层已经拼进产物的字节数 —— 它是"从这里起还缺多少"的唯一依据，也是提前并发的
// 依据（见 launch）。dst 参数不用：会话自己按 shardPath 管文件名（与装配层同一个函数算出来）。
func (s *shardSession) get(ctx context.Context, i int, written int64, _ string) error {
	if err := ctx.Err(); err != nil {
		return err
	}
	s.mu.Lock()
	if _, started := s.jobs[i]; !started {
		n := s.launch(i, written)
		for j := i; j < i+n && j <= shardMax; j++ {
			s.start(j)
		}
	}
	job := s.jobs[i]
	s.mu.Unlock()

	select {
	case <-job.done:
		return job.err
	case <-ctx.Done():
		// 取消：**不删**盘上的半截片（那是下次的续传起点），如实把 ctx 的错误报上去。
		return ctx.Err()
	}
}

// launch 决定"从第 i 片起，这一次提前并发几片"（调用方持锁）。
//
// 依据：清单 size 是权威 —— 从第 i 片起还缺 remaining 字节；已观测到的完整片长 hint 是后续片长的
// 上界（发布方是定长切法：现场 16,777,216 ×3 + 尾片 15,399,825），所以**至少**还需要
// ceil(remaining/hint) 片。用"下界"而不是猜一个数：估少了只是下一波再取，不会漏；
// 估多了才可能多要一片 —— 而那只发生在"后面的片比已见过的最长片还长"这种**与发布约定不符**的
// 形状上，代价最多是一个探测请求（源上没有这片就是 404，装配到清单 size 够就停，字节也绝不会
// 进产物）。既有的"凑够就停、上限 shardMax"两条保证一条没动。
// 冷启动（还没有任何一片的实测长度）先只取一片：量出单片长度，后面的才有把握并发。
func (s *shardSession) launch(i int, written int64) int {
	n := 1
	if s.p.Size > 0 && s.hint > 0 {
		if remaining := s.p.Size - written; remaining > 0 {
			n = int((remaining + s.hint - 1) / s.hint)
		}
	}
	if n < 1 {
		n = 1
	}
	if n > s.bound {
		n = s.bound
	}
	if n > shardMax-i+1 {
		n = shardMax - i + 1
	}
	return n
}

// start 记下第 i 片的任务，并在需要时真的发出去（调用方持锁）。
func (s *shardSession) start(i int) {
	job := &shardJob{done: make(chan struct{})}
	s.jobs[i] = job
	// ① 完整片已经在盘上（上一轮拼到一半就断在这里）→ 一个字节都不重下。
	if n, ok := regularSize(shardPath(s.dest, i)); ok {
		job.size, job.reused = n, true
		logf(s.log, "  · %s 用盘上已有的分片（%d 字节），不重下", s.p.URL+shardPart(i), n)
		close(job.done)
		return
	}
	// ② 真下载：任务跑在会话自己的 ctx 上，close() 能把它们一起收掉。
	// slots 是**硬上限**：launch 只决定"提前发几片"（调度），同时在跑的下载由这把信号量卡死，
	// 并发度配置错了也不会把源打成限流。
	s.bg.Add(1)
	go func() {
		defer s.bg.Done()
		defer close(job.done)
		select {
		case s.slots <- struct{}{}:
		case <-s.ctx.Done():
			job.err = s.ctx.Err()
			return
		}
		defer func() { <-s.slots }()
		n, reused, err := s.downloadShard(s.ctx, i)
		job.size, job.reused, job.err = n, reused, err
		if err == nil && n > 0 {
			s.mu.Lock()
			if n > s.hint {
				s.hint = n
			}
			s.mu.Unlock()
		}
	}()
}

// reusedAny 报告本轮有没有用到盘上的残留（fetchShards 据此判断"拼装不过"要不要丢掉重来）。
// 必须在 close()（等所有后台任务退出）之后调用。
func (s *shardSession) reusedAny() bool {
	s.mu.Lock()
	defer s.mu.Unlock()
	for _, j := range s.jobs {
		if j.reused {
			return true
		}
	}
	return false
}

// addProgress 按整包口径推进进度。并发取片时多个 goroutine 都会调它，所以累计与回调都在锁里做：
// 界面拿到的数字必须单调不回退，否则进度条会来回跳（与取整包时同一口径）。
func (s *shardSession) addProgress(n int64) {
	if n <= 0 {
		return
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	s.agg += n
	if s.prog != nil {
		s.prog(s.p.Name, s.agg, s.p.Size)
	}
}

// monotonicProgress 包一层"只增不减"的进度：done 永远不会比上一回小。
//
// 为什么需要：拼装结果与清单不符时会丢掉盘上的旧残留重来一遍（见 fetchShards），
// 而第二遍的字节数是重新从 0 累计的 —— 界面上的进度条不该倒着走。
func monotonicProgress(prog func(name string, done, total int64)) func(name string, done, total int64) {
	if prog == nil {
		return nil
	}
	var mu sync.Mutex
	var high int64
	return func(name string, done, total int64) {
		mu.Lock()
		if done < high {
			done = high
		}
		high = done
		mu.Unlock()
		prog(name, done, total)
	}
}

// deletePartial 决定"长度不符的半截片"要不要删（`total` 是服务端声明的这一片长度）。
//
// 唯一的判据是"留下的字节还能不能当下一轮的断点"：
//   - canceled：这一轮的字节就是**断点**（业主手动中止一次不能白下），留下；
//   - size < total：只收到了这么多，也是断点（EOF 早到 / 中间层掐连接），留下；
//   - size > total：比服务端声明的这一片还长 —— 这不是本清单的续传起点，留着每一轮都要发
//     一次注定失败的 Range 请求，丢掉（与 claimLeftovers 的"单片比整包还大"同一口径）。
func deletePartial(canceled bool, size, total int64) bool { return !canceled && size > total }

// close 收尾：取消还没完成的后台取片（失败/取消时不让它们在后台接着写盘），并等它们真的退出 ——
// 调用方返回之后，这个包的分片文件不会再被改动（否则下一轮 stat 到的状态说不清）。
//
// 幂等（closeOnce）：cleanup.stop 与 defer s.close() 都会调它，绝不会漏等后台任务。
func (s *shardSession) close() {
	s.closeOnce.Do(func() {
		s.cancel()
		s.bg.Wait()
	})
}

// client 返回下载器用的 HTTP 客户端（缺省与 update.Downloader 一致：分阶段超时 + 统一 UA）。
// 借它而不是自造一个，是为了让分片下载与整包下载有同一套超时/代理/产品标识。
func (s *shardSession) client() *http.Client {
	if s.d != nil && s.d.Client != nil {
		return s.d.Client
	}
	return http.DefaultClient
}

// downloadShard 把第 i 片取到 <dest>.shardNN，返回落盘字节数与"有没有用到盘上的残留"。
//
// 文件约定与 update.Downloader.Fetch 同源（半截文件是 <路径>.part，取全后改名），但这里不直接
// 用它：续传的判据是 Content-Range 里的**区间起点**与 416（半截片其实已经完整）——"接着写会不会
// 把字节拼错"全靠这两个信号，而 Fetch 不把它们暴露出来（它自己那套对整包是够的）。
func (s *shardSession) downloadShard(ctx context.Context, i int) (int64, bool, error) {
	dst := shardPath(s.dest, i)
	n, reused, retry, err := s.shardOnce(ctx, i, dst)
	if err != nil || !retry {
		return n, reused, err
	}
	// 服务端没按我们要的区间回答（不认 Range / 区间起点对不上）：半截片已在 shardOnce 里作废，
	// 这里干净重来一次 —— 绝不把新旧字节混着拼起来。
	n2, reused2, _, err2 := s.shardOnce(ctx, i, dst)
	return n2, reused2, err2
}

// shardOnce 尝试取第 i 片一次。retry=true 表示"本地半截片已作废，值得干净重来一次"。
func (s *shardSession) shardOnce(ctx context.Context, i int, dst string) (size int64, reused, retry bool, err error) {
	part := dst + ".part"
	have := int64(0)
	if n, ok := regularSize(part); ok {
		have = n
	}
	req, err := http.NewRequestWithContext(ctx, http.MethodGet, s.url+shardPart(i), nil)
	if err != nil {
		return 0, false, false, err
	}
	if have > 0 {
		req.Header.Set("Range", fmt.Sprintf("bytes=%d-", have))
		logf(s.log, "  · %s 从断点 %d 字节续传", s.p.URL+shardPart(i), have)
	}
	resp, err := s.client().Do(req)
	if err != nil {
		// 连不上 / 被取消：半截片原样留着，下一轮从断点接着写。
		return 0, false, false, fmt.Errorf("下载失败：%w", err)
	}
	defer resp.Body.Close()

	total := int64(0) // 服务端声明的"这一片有多长"（0 / 负数 = 未知）
	switch resp.StatusCode {
	case http.StatusOK:
		if have > 0 {
			logf(s.log, "  · %s 的服务端不认续传（忽略 Range），这一片从头重下", s.p.URL+shardPart(i))
		}
		// 从头写：必须先清掉半截片再追加 —— 绝不能接着旧字节写。
		have = 0
		if err := os.Remove(part); err != nil && !os.IsNotExist(err) {
			return 0, false, false, err
		}
		total = resp.ContentLength
	case http.StatusPartialContent:
		start, t, ok := parseContentRange(resp.Header.Get("Content-Range"))
		if !ok || start != have || (t > 0 && have > t) {
			// 区间头缺失 / 起点对不上 / 半截片比服务端的全长还长：接着写就会把新旧字节拼在一起。
			// 处理：半截片一律作废（丢掉，绝不原地续写）。
			_ = os.Remove(part)
			if have == 0 {
				// 我们没要区间，服务端却回了 206：这份响应没法用，重发也是一样的结果。
				return 0, false, false, fmt.Errorf("服务端回了无法使用的续传响应（Content-Range %q）",
					resp.Header.Get("Content-Range"))
			}
			// 多半是中间层改写了 Range（或源上的片变过）：报一句，然后干净重来一次。
			logf(s.log, "  · %s 的服务端续传区间对不上（Content-Range %q，本地已有 %d 字节），这一片作废重下",
				s.p.URL+shardPart(i), resp.Header.Get("Content-Range"), have)
			return 0, false, true, nil
		}
		if t > 0 && have == t {
			// 半截片其实已经够长（上一次断在改名那一步）：直接落位，零下载。
			if err := os.Rename(part, dst); err != nil {
				return 0, false, false, err
			}
			logf(s.log, "  · %s 盘上的半截片已经是完整的一片（%d 字节），直接采用", s.p.URL+shardPart(i), have)
			return have, true, false, nil
		}
		total = t
	case http.StatusRequestedRangeNotSatisfiable:
		// 416：请求起点越过了文件末尾 —— 要么半截片已经完整，要么它是旧残留（比源上的片还长）。
		_, t, _ := parseContentRange(resp.Header.Get("Content-Range"))
		if have > 0 && t == have {
			if err := os.Rename(part, dst); err != nil {
				return 0, false, false, err
			}
			logf(s.log, "  · %s 盘上的半截片已经是完整的一片（%d 字节），直接采用", s.p.URL+shardPart(i), have)
			return have, true, false, nil
		}
		_ = os.Remove(part)
		if have > 0 {
			return 0, false, true, nil
		}
		return 0, false, false, fmt.Errorf("下载失败：HTTP %d", resp.StatusCode)
	default:
		// 确定性失败（404 / 403 / 5xx…）：这一片源上就是取不到，盘上的半截片也没有续传价值
		// （下一轮还是会打到同一个响应），就地清掉 —— 不留一个每轮都要发一次的无效 Range 请求。
		_ = os.Remove(part)
		return 0, false, false, fmt.Errorf("下载失败：HTTP %d", resp.StatusCode)
	}

	if err := os.MkdirAll(filepath.Dir(dst), 0o755); err != nil {
		return 0, false, false, err
	}
	f, err := os.OpenFile(part, os.O_CREATE|os.O_WRONLY|os.O_APPEND, 0o644)
	if err != nil {
		return 0, false, false, err
	}
	buf := make([]byte, 256*1024)
	for {
		n, rerr := resp.Body.Read(buf)
		if n > 0 {
			if _, werr := f.Write(buf[:n]); werr != nil {
				_ = f.Close()
				return 0, false, false, werr
			}
			s.addProgress(int64(n))
		}
		if rerr == io.EOF {
			break
		}
		if rerr != nil {
			_ = f.Close()
			// 中断 / 取消：**保留** .part（下一轮用 Range 接着写）—— 跨国取 64 MB，
			// "取消一次就全白下"是不能接受的。
			return 0, false, false, fmt.Errorf("下载中断（可续传重试）：%w", rerr)
		}
	}
	if err := f.Sync(); err != nil {
		_ = f.Close()
		return 0, false, false, err
	}
	if err := f.Close(); err != nil {
		return 0, false, false, err
	}
	st, err := os.Stat(part)
	if err != nil {
		return 0, false, false, err
	}
	if total > 0 && st.Size() != total {
		// 服务端说这一片是 total 字节、落盘却不是：**绝不能**把它当完整片拼进去。
		//
		// 但"落盘少了"与"落盘多了"是两件完全不同的事，收尾也必须分开（2026-10-06 业主口径：
		// 中止一次不能毁掉断点）：
		//   - 少（EOF 早到 / 被取消，比如用户关掉启动器）：收到的字节就是**断点**，必须原样留下。
		//     这里原本无条件 os.Remove(part) —— 取消恰好落在"响应体提前结束"这条收尾顺序上时
		//     （h2 的 END_STREAM 早到、或中间层把连接干净掐掉），跨国取 64 MB 的断点就被删了，
		//     下一次得从零开始；这正是业主现场"手动中止一次就全白下"的故障。
		//   - 多（比服务端声明的这一片还长）：绝不是本清单的续传起点，留下只会每轮都发一次
		//     越界的 Range 请求，按陈旧残留丢掉（claimLeftovers 的单片上限是同一个口径）。
		canceled := ctx.Err() != nil // 取消之后 ctx.Err() 一直有效，在函数返回前读是稳的
		if deletePartial(canceled, st.Size(), total) {
			_ = os.Remove(part)
		} else {
			logf(s.log, "  · %s 只收到 %d / %d 字节，按断点保留（下一轮从这里续）",
				s.p.URL+shardPart(i), st.Size(), total)
		}
		return 0, false, false, fmt.Errorf("分片 %s 长度不符（期望 %d 字节，实际 %d 字节）",
			s.p.URL+shardPart(i), total, st.Size())
	}
	if err := os.Rename(part, dst); err != nil {
		return 0, false, false, err
	}
	logf(s.log, "  · %s 取全（%d 字节%s）", s.p.URL+shardPart(i), st.Size(), resumedNote(have))
	return st.Size(), have > 0, false, nil
}

// resumedNote 给"这是续传来的"补一句（日志里一眼能看出这片的字节不全来自本轮）。
func resumedNote(have int64) string {
	if have > 0 {
		return "，其中前 " + strconv.FormatInt(have, 10) + " 字节来自断点"
	}
	return ""
}

// parseContentRange 解析 "bytes <start>-<end>/<total>"；416 的 "bytes */<total>" 里 start = -1。
//
// 为什么要自己解析：续传的判据不是"服务端回了 206"，而是"回的区间起点正是我们要的那个字节" ——
// 起点对不上就接着写，拼出来的东西一定错（代理改写、文件变过、服务端自作主张都可能）。
func parseContentRange(v string) (start, total int64, ok bool) {
	v = strings.TrimSpace(v)
	if len(v) < len("bytes") || !strings.EqualFold(v[:len("bytes")], "bytes") {
		return 0, 0, false
	}
	spec := strings.TrimSpace(v[len("bytes"):])
	slash := strings.IndexByte(spec, '/')
	if slash < 0 {
		return 0, 0, false
	}
	head, tail := strings.TrimSpace(spec[:slash]), strings.TrimSpace(spec[slash+1:])
	if head == "*" {
		start = -1
	} else {
		dash := strings.IndexByte(head, '-')
		if dash <= 0 {
			return 0, 0, false
		}
		s, err := strconv.ParseInt(strings.TrimSpace(head[:dash]), 10, 64)
		if err != nil {
			return 0, 0, false
		}
		start = s
	}
	if tail != "*" {
		t, err := strconv.ParseInt(tail, 10, 64)
		if err != nil {
			return 0, 0, false
		}
		total = t
	}
	return start, total, true
}

// packageReady 判断盘上这个包是否已就绪且与清单一致（大小 + sha256）。
// 清单没给 size 或 sha256 时只按给出的那一项判（清单格式允许的宽松情形）。
func packageReady(path string, p Package) bool {
	st, err := os.Stat(path)
	if err != nil || !st.Mode().IsRegular() {
		return false
	}
	if p.Size > 0 && st.Size() != p.Size {
		return false
	}
	if p.SHA256 == "" {
		return p.Size > 0
	}
	sum, err := update.FileSHA256(path)
	if err != nil {
		return false
	}
	return strings.EqualFold(sum, p.SHA256)
}

// appendFile 把 src 的字节追加到 out，返回追加的字节数。
func appendFile(out *os.File, src string) (int64, error) {
	in, err := os.Open(src)
	if err != nil {
		return 0, err
	}
	defer in.Close()
	return io.Copy(out, in)
}

// regularSize 返回普通文件的大小（不存在 / 不是普通文件时 ok=false）。
func regularSize(path string) (int64, bool) {
	st, err := os.Stat(path)
	if err != nil || !st.Mode().IsRegular() {
		return 0, false
	}
	return st.Size(), true
}

// removeShards 收掉一个包的**全部**分片残留（完整片与半截片）。
//
// 用在三处：成功落位之后（分片已是无用的中间物）、本地那条路失败时（拷贝出来的副本）、
// 以及"确认盘上那些是旧残留"时（拼装过不了清单校验）。
func removeShards(dest string) {
	for i := 1; i <= shardMax; i++ {
		removeTemp(shardPath(dest, i))
	}
}

// removeTemp 清掉一个临时文件及其续传文件（下载器的 <path>.part）。
//
// 失败路径上"一个半成品都不留"是硬要求：留着它，下一次 stat 到就可能被当成"已就绪"。
func removeTemp(path string) {
	_ = os.Remove(path)
	_ = os.Remove(path + ".part")
}
