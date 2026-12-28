package toolchain

// 「整合包内已经躺着发布方的包文件」这条路（业主 2026-10-05/06 口径）：
//
//	「按规则，这种情况下点「更新到最新」仍会取预编译程序。请先跑一次：
//	  **这个在点击编译的时候检查到就应该自动解压**」
//
// 现场形态：整合包的 tools\ 下就放着 tools-go.zip、tools-gopath-mod.zip（或它的 .partNN 分片）、
// tools-server-src.zip —— 它们是发布方随包放好的运行时包，**只是没有解压**。业主的盘上
// tools\go\bin\go.exe 与 tools\gopath\pkg\mod 都不存在，于是既有判据（"编译环境**解压好了**吗"）
// 判否，走了"按发布清单取回预编译服务端程序"那条路 —— 包就在手边，却去网上取程序。
//
// 更细的一层原因（本文件存在的直接理由）：即使走到了取包那一步，下载落点是
// `tools\<包名>.zip`（如 tools\go.zip），而随包放的文件按清单 url 命名（tools\tools-go.zip）
// —— 两个路径根本不是同一个文件，所以盘上那份包**从来没被看过一眼**（见 LocalPackagePath）。
//
// 本文件只回答一个问题：这个包能不能**只用整合包内的文件**取到可解压的字节 ——
//   - 整包在盘上，且与清单 size+sha256 逐字节一致；或
//   - 整包不在（或校验不符），但两位补零的分片 .part01… 按名称顺序拼起来正好是清单的 size+sha256。
//
// 能，就一个字节都不下载（解压那一步见 install）；不能（文件不在 / 校验不符），交给既有的网络
// 路径（fetchPackage：同一个源的整包 → 分片），**并如实报出期望与实际**——校验不符的本地文件
// 绝不被静默拿去解压。
//
// 清单从哪来：整合包自带的 tools\manifest.json（LoadLocalManifest，零网络）。发布方把它随包
// 放进 tools\，于是**断网**时也能校验盘上的包文件 —— 这是"源不可达也能就地解压"的前提，
// 也是业主那句"网络只补真正缺的"能成立的原因。

import (
	"context"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"strings"

	"dfolauncher/internal/logbus"
	"dfolauncher/internal/sources"
	"dfolauncher/internal/update"
)

// LocalManifestRel 是整合包内自带的依赖清单路径。
//
// 与发布仓库里的 ManifestRel 同值：发布方把同一份清单随包放进 tools\。**不复用** ManifestRel
// 这个名字是刻意的 —— 一个说的是"发布仓库里的路径"（FetchManifest 用），一个说的是"整合包里的
// 本地文件"（LoadLocalManifest 用），两者同值时由本行显式钉住，改名时不会漏掉一侧。
const LocalManifestRel = "tools/manifest.json"

// LocalSource 是"这一轮由整合包内自带的文件提供"的源标记。
//
// 它**不是**一个发布源：Repo 写的是"（整合包内）"而不是任何仓库地址，任何拿 Repo 去拼 URL 的
// 代码在这里都会得到一个明显不对的地址 —— 这正是我们要的：就地解压这条路不该再发任何请求。
var LocalSource = sources.Source{Repo: "(整合包内)", Label: "整合包内自带的包文件"}

// LocalManifestPath 返回整合包内自带清单的绝对路径。
func LocalManifestPath(root string) string {
	return filepath.Join(root, filepath.FromSlash(LocalManifestRel))
}

// LoadLocalManifest 读整合包内自带的依赖清单（**零网络**）。读不到 / 解析失败 / 清单为空时返回错误。
//
// 清单为空（没有 packages）时按错误处理：真正的发布清单不可能一个包都没有，那多半是玩家或工具
// 写坏的占位文件；拿它去判"本地文件够不够用"会把一切都判成"清单里没这个包"。
func LoadLocalManifest(root string) (*Manifest, error) {
	if strings.TrimSpace(root) == "" {
		return nil, fmt.Errorf("未找到整合包目录")
	}
	path := LocalManifestPath(root)
	data, err := os.ReadFile(path)
	if err != nil {
		return nil, fmt.Errorf("整合包内没有依赖清单 %s：%w", LocalManifestRel, err)
	}
	var m Manifest
	if err := json.Unmarshal(data, &m); err != nil {
		return nil, fmt.Errorf("整合包内的依赖清单 %s 格式错误：%w", LocalManifestRel, err)
	}
	if len(m.Packages) == 0 {
		return nil, fmt.Errorf("整合包内的依赖清单 %s 没有声明任何包", LocalManifestRel)
	}
	return &m, nil
}

// LocalPackagePath 把清单里的 url 换成**整合包内**那个文件的路径（相对包根）。
//
// 为什么按 url 而不是 p.Name+".zip"：清单 url 是发布方在源上的文件名
// （tools/tools-go.zip），而下载落点是 tools/<包名>.zip（tools/go.zip）—— 两者不是同一个路径。
// 随包放的文件按 url 命名，所以只有 url 能指到它。这一条就是"盘上的包从来没被用到"的根因。
//
// 只接受"相对、不含 ..、不以 / 开头"的 url：清单是外部输入，本地文件路径绝不能被它带出包根
// （越界读毫无必要，且会让"解压"这条链的边界失去意义）。不合规时返回空串，调用方按"没有本地
// 文件"处理。
func LocalPackagePath(root string, p Package) string {
	rel := strings.TrimSpace(filepath.ToSlash(p.URL))
	if rel == "" || strings.Contains(rel, ":") {
		// ":" 一律不认：那可能是盘符（C:/x.zip）或 URI（file:///…），都不是"整合包内相对路径"。
		return ""
	}
	if strings.HasPrefix(rel, "/") || strings.HasPrefix(rel, "../") ||
		strings.Contains(rel, "/../") || rel == ".." {
		return ""
	}
	if root == "" {
		return ""
	}
	return filepath.Join(root, filepath.FromSlash(rel))
}

// LocalPackageAvailable 报告这个包能不能**只用整合包内的文件**满足（零网络）：
//
//   - 整包在盘上且与清单 size+sha256 一致 → 直接用；或
//   - 整包不在（或不一致），但分片 .part01… 按名称顺序拼起来正好是清单的 size+sha256
//     → 就地拼装（只做流式校验、不落盘，见 localShardsReady）。
//
// 判据与取包那一步（install → localArchive）同源：判据说"可用"时，取包那一步必然能就地拿到
// 字节；两边不一致就会出现"决策说能编、编译时又要下载"的漂移，那是这条链上最贵的错误。
func LocalPackageAvailable(root string, p Package) bool {
	local := LocalPackagePath(root, p)
	if local == "" {
		return false
	}
	if packageReady(local, p) {
		return true
	}
	return localShardsReady(local, p)
}

// LocalAvailableNames 返回 names 里**还不能**只用本地文件满足的包名（保持调用方给出的顺序）。
//
// 决策层（internal/buildenv.CompileEnvAvailable）用它回答"编译环境能不能物化"：空 = 全都能。
// 返回的是"还差哪些"而不是一个 bool，是为了让调用方能说清"差哪一件"（报错与日志都要用）。
func LocalAvailableNames(root string, m *Manifest, names []string) []string {
	if m == nil {
		return append([]string(nil), names...)
	}
	byName := make(map[string]Package, len(m.Packages))
	for _, p := range m.Packages {
		byName[p.Name] = p
	}
	var missing []string
	for _, n := range names {
		n = strings.TrimSpace(n)
		if n == "" {
			continue
		}
		p, ok := byName[n]
		if !ok || !LocalPackageAvailable(root, p) {
			missing = append(missing, n)
		}
	}
	return missing
}

// localPresent 报告"盘上有没有这个包的本地痕迹"（整包或第一片分片）。
//
// 用途只有一个：决定"本地清单在、包文件却用不上"这件事要不要写进日志。普通玩家的整合包里
// 带着 tools\manifest.json 但**没有**任何包文件（那是发布源上的东西），那条路一切都是正常的，
// 不该多打一行；而包文件明明在、却校验不符时必须说话（见 localArchive）。
func localPresent(local string) bool {
	if local == "" {
		return false
	}
	if st, err := os.Stat(local); err == nil && st.Mode().IsRegular() {
		return true
	}
	if st, err := os.Stat(local + shardPart(1)); err == nil && st.Mode().IsRegular() {
		return true
	}
	return false
}

// localShardsPresent 报告"第一片分片在不在"—— 分片拼装这条路要不要试，只看它。
func localShardsPresent(local string) bool {
	if local == "" {
		return false
	}
	st, err := os.Stat(local + shardPart(1))
	return err == nil && st.Mode().IsRegular()
}

// localShardsReady 按名称顺序**流式**校验本地分片：总字节 == 清单 size，且拼起来的 sha256 == 清单 sha256。
//
// 为什么只校验不落盘：这个判据会被反复调用（决策一次、取包一次），留下一份 65 MB 的临时拼装
// 产物既浪费空间与时间，又给"半成品看起来已就绪"留下口子（那是这类缓存最恶心的故障）。
// 真正落盘的那一次由 shardsInto 负责：同一个校验口径 + 原子改名，两种来源共用一份实现。
//
// 口径与 assembleShards 逐字一致：两位补零命名、按名称顺序、硬上限 shardMax、清单 size 是权威
// （凑够就停，发布方换了片数也不会多读）。清单没给 sha256 时退化成"只看 size"（与 packageReady
// 的宽松情形一致）。
func localShardsReady(local string, p Package) bool {
	if local == "" || p.Size <= 0 {
		// 没有清单口径就无法校验分片：宁可不认（走网络），也不能拿一堆字节拼起来就用。
		return false
	}
	h := sha256.New()
	var total int64
	for i := 1; i <= shardMax; i++ {
		path := local + shardPart(i)
		st, err := os.Stat(path)
		if err != nil || !st.Mode().IsRegular() {
			break
		}
		f, err := os.Open(path)
		if err != nil {
			return false
		}
		n, err := io.Copy(h, f)
		_ = f.Close()
		if err != nil {
			return false
		}
		total += n
		if total >= p.Size {
			break
		}
	}
	if total != p.Size {
		return false
	}
	if p.SHA256 == "" {
		return true
	}
	return strings.EqualFold(hex.EncodeToString(h.Sum(nil)), p.SHA256)
}

// localMismatchText 描述盘上这份本地文件与清单差在哪（**期望与实际都给全**），供日志用。
//
// 没有本地文件、或本地文件与清单一致时返回空串。走这条路才会去算整包 sha256（65 MB 读一遍），
// 而它只在校验已经不过的失败路径上被调用 —— 那时"差多少"比省一次哈希重要得多。
func localMismatchText(local string, p Package) string {
	if local == "" || packageReady(local, p) {
		return ""
	}
	st, err := os.Stat(local)
	if err != nil || !st.Mode().IsRegular() {
		return ""
	}
	gotSHA, sumErr := update.FileSHA256(local)
	if sumErr != nil {
		gotSHA = "（读不出来：" + sumErr.Error() + "）"
	}
	return fmt.Sprintf("%s：期望 size=%d sha256=%s；实际 size=%d sha256=%s",
		local, p.Size, p.SHA256, st.Size(), gotSHA)
}

// localArchive 尝试**只用整合包内的文件**取到这个包可解压的字节，返回归档路径与清理函数。
//
// 成功（ok=true）时两种形态：
//   - 整包可用 → 直接返回随包那份文件的路径，cleanup 为 nil（**绝不删发布方随包放的文件**）；
//   - 只有分片可用 → 就地拼装到下载落点 tools\<包名>.zip，cleanup 负责把它收掉（拼装产物是
//     一次性的中间物，与网络取回的那份同等对待）。
//
// 失败（ok=false）时按既有策略交给网络，并且已经如实报出本地文件/分片为什么不采用
// （期望与实际都在消息里）—— 绝不让一个校验不符的本地文件静默进入解压。
func localArchive(ctx context.Context, root string, p Package, log *logbus.Bus) (string, func(), bool) {
	local := LocalPackagePath(root, p)
	if local == "" {
		return "", nil, false
	}
	if packageReady(local, p) {
		logf(log, "%s 使用整合包内自带的 %s（size+sha256 与清单一致），不下载", p.Name, relPath(root, local))
		return local, nil, true
	}
	if msg := localMismatchText(local, p); msg != "" {
		// 本地那份不能用了：说清期望与实际，再按既有策略改从发布源取回（本地文件原样保留，
		// 不删不改 —— 它是玩家的证据，也可能是他手工放错的那一份）。
		warnf(log, "%s 的本地包文件校验不过，不采用：%s", p.Name, msg)
		logf(log, "%s 改按既有策略从发布源取回（本地文件保持原样）", p.Name)
	}
	if !localShardsPresent(local) {
		return "", nil, false
	}
	dest := filepath.Join(root, "tools", p.Name+".zip")
	used, err := localShardsInto(ctx, local, dest, p, log)
	if err != nil {
		warnf(log, "%s 的本地分片不能就地拼装，改按既有策略从发布源取回：%v", p.Name, err)
		return "", nil, false
	}
	logf(log, "%s 由整合包内的 %d 个分片就地拼装并通过校验（零下载）", p.Name, used)
	return dest, func() { removeTemp(dest) }, true
}

// localShardGet 造出"从整合包内拷第 i 片"的取片函数（与网络取片共用 shardsInto 的拼装/校验）。
func localShardGet(local string) shardGet {
	return func(_ context.Context, i int, _ int64, dst string) error {
		return copyFile(local+shardPart(i), dst)
	}
}

// copyFile 把 src 拷到 dst（O_EXCL：目标已存在就报错，绝不悄悄覆盖别人的东西）。
//
// 分片走的路径与网络下载完全一样（先落 shardTmp，拼完 append 再删），所以两种来源的
// 原子性、失败清理与大小/哈希校验都是同一段代码。
func copyFile(src, dst string) error {
	in, err := os.Open(src)
	if err != nil {
		return err
	}
	defer in.Close()
	if err := os.MkdirAll(filepath.Dir(dst), 0o755); err != nil {
		return err
	}
	out, err := os.OpenFile(dst, os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0o644)
	if err != nil {
		return err
	}
	if _, err := io.Copy(out, in); err != nil {
		_ = out.Close()
		return err
	}
	return out.Close()
}

// relPath 把绝对路径写成相对包根的形式（日志里印 "tools\tools-go.zip" 比印整条绝对路径好读）。
func relPath(root, p string) string {
	rel, err := filepath.Rel(root, p)
	if err != nil {
		return p
	}
	return filepath.ToSlash(rel)
}

// localShardMismatchText 描述"本地分片为什么拼不出清单口径"：期望的 size/sha256，与按名称顺序
// 能读到的片数/总字节。整包不在、只有分片时才用得上（整包的问题由 localMismatchText 说）。
func localShardMismatchText(root, local string, p Package) string {
	if local == "" {
		return ""
	}
	var total int64
	used := 0
	for i := 1; i <= shardMax; i++ {
		st, err := os.Stat(local + shardPart(i))
		if err != nil || !st.Mode().IsRegular() {
			break
		}
		total += st.Size()
		used++
		if p.Size > 0 && total >= p.Size {
			break
		}
	}
	if used == 0 {
		return ""
	}
	return fmt.Sprintf("%s：期望 size=%d sha256=%s；实际按名称顺序读到 %d 片共 %d 字节",
		relPath(root, local), p.Size, p.SHA256, used, total)
}

// localRound 报告"这一轮能不能**只用整合包内的文件**完成"。
//
// 返回本地清单、点名的包（选中集，与网络路径的 selected 同义）、这次真要解压的包（按 force 与
// 清单的 check 过滤后的队列）与 ok。
//
// ok=false 的三种情形（都交给调用方的网络路径，语义与改前一致）：
//   - 整合包内没有 tools\manifest.json（"只有一个 exe"的玩家第一次补齐时就是这样）；
//   - 点名的包在这份清单里没有（"清单太旧"的结论由网络那边如实报错给出）；
//   - 缺的包里有任何一个本地满足不了（文件不在盘上、或与清单 size+sha256 不符）。
//
// 第三种里"盘上确实有这个包的痕迹"时**必须说话**：它是"为什么又去联网了"的唯一答案，
// 而且必须给全期望与实际（业主口径：校验不符的本地文件绝不能被静默采用）。痕迹都没有时保持
// 安静 —— "整合包里只有清单、包都在源上"是普通玩家的常规形态，不该平添噪音。
func localRound(root string, names []string, force bool, log *logbus.Bus) (m *Manifest, selected, queue []Package, ok bool) {
	lm, err := LoadLocalManifest(root)
	if err != nil {
		return nil, nil, nil, false
	}
	sel, selErr := SelectPackages(lm, names)
	if selErr != nil {
		return nil, nil, nil, false
	}
	if force {
		// 强制语义在网络那条路上是"忽略 check，重新取一遍"；本地这条路同样重新解压一遍
		// （字节是同一份，效果等价，而且零下载）。
		queue = sel
	} else {
		want := make(map[string]bool, len(sel))
		for _, p := range sel {
			want[p.Name] = true
		}
		for _, p := range Missing(root, lm) {
			if want[p.Name] {
				queue = append(queue, p)
			}
		}
	}
	for _, p := range queue {
		if LocalPackageAvailable(root, p) {
			continue
		}
		local := LocalPackagePath(root, p)
		if localPresent(local) {
			if msg := localMismatchText(local, p); msg != "" {
				warnf(log, "整合包内的 %s 校验不过，不采用（改按发布源取回）：%s", p.Name, msg)
			} else if msg := localShardMismatchText(root, local, p); msg != "" {
				warnf(log, "整合包内的 %s 分片拼不出清单口径（改按发布源取回）：%s", p.Name, msg)
			}
		}
		return nil, nil, nil, false
	}
	return lm, sel, queue, true
}

// installLocal 只用整合包内的文件把点名的包解压到位（**零网络**）。
//
// 本地文件在"判据"与"取用"之间被改动/删掉时明确报错，绝不悄悄转去联网：这一轮的前提就是
// "一个请求都不发"，半路改道会让"零下载"这句话变成假的。
func installLocal(ctx context.Context, root, destRoot string, p Package, log *logbus.Bus, progress func(name string, done, total int64)) error {
	archive, cleanup, ok := localArchive(ctx, root, p, log)
	if !ok {
		return fmt.Errorf("整合包内没有可用的 %s 包文件（%s 或其分片不在、或与清单 size+sha256 不符）",
			p.Name, LocalPackagePath(root, p))
	}
	if cleanup != nil {
		defer cleanup()
	}
	return extractInto(destRoot, archive, p, log, progress)
}

// installQueueLocal 顺序解压"就地解压"这一轮队列里的包，返回是否真的解压过东西。
func installQueueLocal(ctx context.Context, root, destRoot string, queue []Package, log *logbus.Bus, progress func(name string, done, total int64)) (bool, error) {
	installed := false
	for _, p := range queue {
		if err := installLocal(ctx, root, destRoot, p, log, progress); err != nil {
			return installed, err
		}
		installed = true
	}
	return installed, nil
}
