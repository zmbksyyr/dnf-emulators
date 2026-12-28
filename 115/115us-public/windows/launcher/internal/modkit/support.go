// 本文件是四层引擎与既有两层（v1）共用的基础工具，以及**服务端层落位**的核心。
//
// 服务端层为什么要单独一块代码：服务端是"就地 go build"的（启动器
// internal/serverbuild），所以服务端 mod 的本质是**一个参与编译的 Go 包**，
// 而不是磁盘上的一堆文件。落位 = 把包内 server/ 目录写进服务端模块的 mods/<id>/，
// 并重写 mods/zz_mods_gen.go 让每个已装 mod 被 import 到。
//
// 编译期注册（B 路线）：每个 mod 的 Go 包必须提供
//
//	func Register()
//
// 由生成的 zz_mods_gen.go 调用；该函数内部往服务端侧的 internal/servermod 注册钩子。
// 类型正确性由 Go 编译器在服务端构建时保证——这就是 B 相对"字符串签名匹配"的价值：
// 钩子签名写错，服务端根本编不出来，不会出现"装了但不生效"的静默失败。
package modkit

import (
	"crypto/sha256"
	"encoding/hex"
	"fmt"
	"io"
	"io/fs"
	"os"
	"path"
	"path/filepath"
	"sort"
	"strings"
)

const (
	// ServerModsDir 是服务端模块内放 mod 源码的目录名（每个 mod 一个子目录）。
	ServerModsDir = "mods"
	// serverModsGenFile 是"把已装 mod import 进来"的生成文件。
	// zz_ 前缀让它在目录列表里排最后，一眼能看出是生成物。
	serverModsGenFile = "zz_mods_gen.go"
	// serverModsGenDir 是生成文件所在目录——**就是 mods/ 本目录**。
	//
	// 业主口径（2026-10-06）：mod 的一切收口到服务端模块根的 mods/ 一处，
	// 生成文件也放这里，不再散到 cmd/wireprobe/。
	//
	// 做法：mods/ 自己成为一个 Go 包（package mods），生成文件在其中暴露
	// RegisterMods()，由服务端主程序 import 调用。这样：
	//   - mod 的源码、清单、生成文件全在 mods/ 下，一处可见；
	//   - 即使一个 mod 都没装，mods/ 目录依然存在且仍是合法 Go 包
	//     （生成文件写 func RegisterMods() {}），主程序不会 import 断掉。
	serverModsGenDir = ServerModsDir
	// serverModsDocFile 说明 mods/ 目录由引擎管理，避免被当成手写代码改坏。
	serverModsDocFile = "README.md"
	// serverModRegisterFunc 是每个服务端 mod 必须提供的入口函数名。
	serverModRegisterFunc = "Register"
	// serverModOwnerFile 是 mod 目录里的来源标记（标明该目录属于哪个 mod）。
	serverModOwnerFile = ".modkit-owner"
	// serverModsGenFunc 是生成文件里对外暴露的调用入口。
	serverModsGenFunc = "RegisterMods"
)

// ServerMods 是服务端层落位后的布局描述（供计划输出与文档使用）。
type ServerMods struct {
	// ModuleDir 是服务端 Go 模块根（<root>/server/work/dfo-lan）。
	ModuleDir string
	// ModsDir 是 mod 源码根（ModuleDir/mods）。
	ModsDir string
	// GenFile 是生成的 mod 加载器文件（mods/zz_mods_gen.go）。
	GenFile string
}

// serverModuleDirFor 解析服务端模块目录。
//
// 两种调用场景：
//   - 启动器进程内：root 是启动器根（含 server/work/dfo-lan），直接拼；
//   - 独立 modkit.exe：root 可能已经是服务端模块目录本身，或启动器根。
//
// 因此这里按"候选路径探测"解析，而不是死拼一个，避免 CLI 与启动器行为不一致。
func serverModuleDirFor(root string) (string, error) {
	abs, err := filepath.Abs(root)
	if err != nil {
		return "", err
	}
	candidates := []string{
		filepath.Join(abs, "server", "work", "dfo-lan"),
		abs,
		filepath.Join(abs, ".."),
		filepath.Join(abs, "..", "server", "work", "dfo-lan"),
	}
	for _, c := range candidates {
		if isServerModule(c) {
			return filepath.Clean(c), nil
		}
	}
	return "", fmt.Errorf("找不到服务端模块目录（在 %s 附近找 server/work/dfo-lan）："+
		"server 层需要能就地编译服务端，请用 --root 指定启动器根或服务端模块根", abs)
}

// isServerModule 判定一个目录是不是服务端 Go 模块根：有 go.mod 且声明 module dfolan。
func isServerModule(dir string) bool {
	b, err := os.ReadFile(filepath.Join(dir, "go.mod"))
	if err != nil {
		return false
	}
	for _, line := range strings.Split(string(b), "\n") {
		line = strings.TrimSpace(line)
		if strings.HasPrefix(line, "module ") {
			return strings.TrimSpace(strings.TrimPrefix(line, "module ")) == "dfolan"
		}
	}
	return false
}

// ServerModsLayout 返回给定 root 下的服务端 mod 布局；模块目录不存在时报错。
func ServerModsLayout(root string) (ServerMods, error) {
	moduleDir, err := serverModuleDirFor(root)
	if err != nil {
		return ServerMods{}, err
	}
	modsDir := filepath.Join(moduleDir, ServerModsDir)
	return ServerMods{
		ModuleDir: moduleDir,
		ModsDir:   modsDir,
		GenFile:   filepath.Join(moduleDir, filepath.FromSlash(serverModsGenDir), serverModsGenFile),
	}, nil
}

// serverModDir 返回某个 mod 在服务端模块里的源码目录。
func serverModDir(moduleDir, modID string) string {
	return filepath.Join(moduleDir, ServerModsDir, modID)
}

// serverModInstalled 报告某个 mod 的服务端源码是否已在模块里。
func serverModInstalled(moduleDir, modID string) bool {
	st, err := os.Stat(serverModDir(moduleDir, modID))
	return err == nil && st.IsDir()
}

// relToModule 生成相对模块根的斜杠路径（计划输出用）。
func relToModule(moduleDir, full string) string {
	rel, err := filepath.Rel(moduleDir, full)
	if err != nil {
		return full
	}
	return filepath.ToSlash(rel)
}

// ServerModImportPath 返回某个 mod 的 Go 导入路径（生成的 mod 加载器要写它）。
func ServerModImportPath(modID string) string {
	return "dfolan/" + ServerModsDir + "/" + modID
}

// serverModGoPackageName 把 mod id 变成合法的 Go 标识符：非 [A-Za-z0-9_] 一律换成 _，并统一小写。
// 例：115us-devpack-pvf → mod_115us_devpack_pvf（加 mod_ 前缀避免数字开头）。
//
// 2026-10-07 起它同时是 **import 别名的基名**（serverModGoImportAlias 在它之上做去重）。
// 注意"统一小写"正是别名会撞名的原因之一：`A-B` 与 `a.b` 都会落到 `mod_a_b` ——
// 所以撞名必须由 serverModGoImportAlias 的 _2/_3 去重兜住，本函数自己保证不了唯一。
func serverModGoPackageName(modID string) string {
	var b strings.Builder
	b.WriteString("mod_")
	for _, r := range strings.ToLower(modID) {
		switch {
		case r >= 'a' && r <= 'z', r >= '0' && r <= '9':
			b.WriteRune(r)
		default:
			b.WriteRune('_')
		}
	}
	return b.String()
}

// serverModGoImportAlias 为**一批** mod id 生成互不相同的 Go import 别名。
//
// 返回 map[modID]alias。**空 id 不在结果里**：生成器的入口先用 sortedUnique 过滤
// （空串本来就不是合法 mod id），所以凡是会被渲染的 id 都一定有别名；调用方也不必
// 自己再清一遍 —— 直接按 sortedUnique 的输出取即可。
//
// # 规则（纯函数、确定性、无 I/O）
//
//  1. 清洗：id 里每个**非** `[A-Za-z0-9_]` 的字符（按 rune）替换成 `_` —— 中文、`.`、`-`、
//     空格、emoji 都算。**不改大小写**（`A-B` → `mod_A_B`）：别名只在这一份生成文件里当
//     标识符用，import 路径才是真身，大小写不参与任何语义。
//     注意 serverModGoPackageName 仍会统一小写，所以 `A-B` 与 `a.b` 最终都塌成 `mod_a_b`
//     —— 这正是第 3 步去重必须存在的原因。
//  2. 加固定前缀 `mod_`：它同时兜住两件事 ——
//     「id 以数字开头」（Go 标识符不能以数字开头）与「清洗后只剩下划线」（纯中文 id 会这样）。
//     因为前缀以字母开头且以 `_` 结尾，`mod_` + 清洗串**永远**匹配 `^[A-Za-z_][A-Za-z0-9_]*$`。
//  3. 去重：清洗会把不同的 id 撞成同一个别名（现场例子：`a-b`、`a.b`、`a b` 都是 `mod_a_b`）。
//     撞名时按**固定顺序**给后来者追加 `_2`、`_3`…（第一次撞给 `_2`，不是 `_1`），
//     直到不再冲突。追加的仍是 `_` + 数字，所以合法性不受影响。
//
// # 顺序从哪来（为什么结果可复现）
//
// 第 3 步必须"第一个用原名、第二个用 _2"才有确定答案，所以这里**不**按 map 遍历（Go 的
// map 遍历顺序是随机的），而是先 sortedUnique + sort.Strings 排出稳定顺序，再按这个顺序
// 依次占名。同一个输入集合，无论调用方怎么传（正序/逆序/带重复），结果逐字节相同。
//
// 回归守门：TestServerModGoImportAlias（合法性 / 互不相同 / 确定性 / 撞名去重）与
// assertAliasedImports（生成器真的按这份别名写 import 与调用）。
func serverModGoImportAlias(ids []string) map[string]string {
	sorted := sortedUnique(ids) // 已经去重 + 稳定排序 + 丢掉空串
	sort.Strings(sorted)        // 显式再排一次：不依赖 sortedUnique 的内部实现
	out := make(map[string]string, len(sorted))
	used := make(map[string]bool, len(sorted))
	for _, id := range sorted {
		base := serverModGoPackageName(id) // 清洗 + mod_ 前缀
		alias := base
		// 撞名就追加 _2、_3…；used 保证"已经发给别人的名字"不会被抢。
		for n := 2; used[alias]; n++ {
			alias = fmt.Sprintf("%s_%d", base, n)
		}
		used[alias] = true
		out[id] = alias
	}
	return out
}

// renderServerModsGen 按已装 mod 列表渲染加载器的完整内容。
//
// 唯一的拼装入口：install / uninstall / 编译前重算三条路径都只调它，
// 所以不存在"某一条路径写的注释文案跟别人不一样"的可能。
//
// # 不变量：`package mods` 在返回值里恰好出现一次（结构保证）
//
// 写法上刻意做成"注释头 + 包声明 + 二选一正文"三段线性拼接：
//   - 注释头 serverModsGenHeader **只含注释**，不含包声明；
//   - 包声明 serverModsGenPackageDecl 在这里**只写一次**，空/非空两条分支都接在它之后；
//   - 两种正文（serverModsGenEmptyForm / import 块 + RegisterMods）都不含包声明。
//
// 因此"多一个 package mods"在结构上不可能发生 —— 它不是靠对齐字符串、也不是靠"记得别写第二遍"。
// 反例（v1.7.6，本次修的就是它）：注释常量内部自带 `package mods`，非空分支再写一次，
// 于是非空产物有两个包声明、`go build ./mods/` 直接语法错，而空形态恰好合法。
//
// # 本次目的：多 server 层 mod 共存 —— 每个 import 一个显式别名（2026-10-07）
//
// 0 个 mod / 1 个 mod 的产物**逐字节保持 v1.7.7 原样**（0 个 = 干净形态；1 个 = 默认
// import + `modpkg.Register()`）。这不是偷懒，是硬要求：已经装了 1 个 mod 的机器上，
// 那份加载器是启动器自己写的，改了它就等于在别人机器上制造一次无意义的 diff。
//
// ≥2 个 mod 时**每一条 import 都带显式别名**，RegisterMods() 按别名逐条调用：
//
//	import (
//	    mod_odyssey_hardcore "dfolan/mods/odyssey.hardcore"
//	    mod_another_one      "dfolan/mods/another-one"
//	)
//
//	func RegisterMods() {
//	    mod_odyssey_hardcore.Register()
//	    mod_another_one.Register()
//	}
//
// 为什么必须这样：所有 mod 都声明 `package modpkg`（见 ModPackageName，这是刻意统一的），
// 而 Go 里**同一个文件不能 import 两个同名包** —— 默认 import 两个 mod 会直接
//
//	mods\zz_mods_gen.go:6:2: modpkg redeclared in this block
//
// `go build ./mods/` 与 `go build ./...` 全部 exit 1。显式别名把"包名"与被引用的
// 标识符解耦：包名照样统一为 modpkg，引用时各叫各的别名，冲突消失。
// 别名由 serverModGoImportAlias 保证合法且互不相同（规则与去重策略见该函数注释）。
//
// 顺序：import 行与 RegisterMods() 的调用都来自同一份 sortedUnique(modIDs)，
// 所以"别名 / import / 调用"三者的顺序由同一个排序决定，与 map 遍历顺序无关。
//
// 行内对齐只为好看（`mod_another_one      "…"`），**不参与任何判据**：改对齐不会改变
// 别名本身，测试比的是逐字节 golden 而不是"是否对齐"。
//
// 回归守门：TestServerModsGenOnlyOnePackageClause / TestServerModsGen{One,Two,Three}ModsGolden /
// TestServerModsGenOneModUnchangedSinceV177 / TestServerModsGenEndToEndLoaderBuilds /
// TestServerModsGenMultiModLoaderBuilds（真跑 go build ./mods/，含旧形态必红）。
func renderServerModsGen(modIDs []string) string {
	ids := sortedUnique(modIDs)
	var b strings.Builder
	b.WriteString(serverModsGenHeader)      // ① 注释头（不含包声明）
	b.WriteString(serverModsGenPackageDecl) // ② 包声明：全文唯一一处
	if len(ids) == 0 {
		// 干净形态：接上"什么都不注册"的正文（= serverModsGenComment 全文）。
		b.WriteString(serverModsGenEmptyForm)
		return b.String()
	}
	if len(ids) == 1 {
		// 单 mod：**保持 v1.7.7 的默认 import 形态，逐字节不变**（见上方"本次目的"）。
		// 一个 import 不可能撞名，所以这里不需要别名。
		b.WriteString("import (\n")
		b.WriteString(fmt.Sprintf("\t%q\n", ServerModImportPath(ids[0])))
		b.WriteString(")\n\n")
		b.WriteString("// RegisterMods 按稳定顺序调用每个 mod 的注册入口。\n")
		b.WriteString("// 服务端在完成配置与存储初始化之后、开始监听之前调用它。\n")
		b.WriteString("func RegisterMods() {\n")
		b.WriteString(fmt.Sprintf("\t%s.%s()\n", ModPackageName, serverModRegisterFunc))
		b.WriteString("}\n")
		return b.String()
	}

	// ≥2 个 mod：每个 import 一个显式别名，按别名逐个调用各自的 Register()。
	aliases := serverModGoImportAlias(ids)
	// 对齐宽度：先算出最长的别名（导入块里别名右对齐到同一条竖线）。
	width := 0
	for _, id := range ids {
		if n := len(aliases[id]); n > width {
			width = n
		}
	}
	b.WriteString("import (\n")
	for _, id := range ids {
		b.WriteString(fmt.Sprintf("\t%-*s %q\n", width, aliases[id], ServerModImportPath(id)))
	}
	b.WriteString(")\n\n")
	b.WriteString("// RegisterMods 按稳定顺序调用每个 mod 的注册入口。\n")
	b.WriteString("// 服务端在完成配置与存储初始化之后、开始监听之前调用它。\n")
	b.WriteString("func RegisterMods() {\n")
	for _, id := range ids {
		// 按别名调用：所有 mod 的包名都是 modpkg，别名才是本文件里唯一的引用名。
		b.WriteString(fmt.Sprintf("\t%s.%s()\n", aliases[id], serverModRegisterFunc))
	}
	b.WriteString("}\n")
	return b.String()
}

// rewriteServerModsGen 重写服务端侧的 mod 加载器 mods/zz_mods_gen.go：只 import 给定的
// mod id 列表（稳定排序），并暴露依次调用它们 Register() 的 RegisterMods()。
//
// 幂等：内容相同不写盘。空列表时写入一个"没有任何 mod"的合法加载器（干净形态），
// 让服务端在没有 mod 的情况下也编得过（而不是留一个引用不存在包的生成文件）。
//
// 这份文件**照常进版本库**（业主 2026-10-06：不提交的话服务端连 mods.RegisterMods() 都没有，
// 谁都别想用 mod）。仓库里提交的是上面那份**干净形态**；本机装了哪些 mod 由引擎写进本机这份：
// `modkit install/uninstall` 会写，编译前 serverbuild 还会按 mods/ 目录现状再重算一次
// （见 SyncServerModsGen）—— 所以别人推上来的加载器内容也不会让本机编不过。
//
// 文案（注释头）以仓库里提交的那份干净形态为准，唯一真源见 serverModsGenComment：
// 生成器写出来的东西与服务端仓提交的逐字节一致，所以在干净 mods/ 上重算**不会**产生
// "把别人维护的注释改回生成器固定文案"的噪音 diff。
func rewriteServerModsGen(moduleDir string, modIDs []string) (changed bool, err error) {
	genDir := filepath.Join(moduleDir, filepath.FromSlash(serverModsGenDir))
	if err := os.MkdirAll(genDir, 0o755); err != nil {
		return false, err
	}
	content := renderServerModsGen(modIDs)
	target := filepath.Join(genDir, serverModsGenFile)
	if same, _ := fileHasContent(target, content); same {
		return false, nil
	}
	if err := os.WriteFile(target, []byte(content), 0o644); err != nil {
		return false, err
	}
	return true, nil
}

// ensureServerModsReadme 只在 `mods/README.md` **不存在**时写一份初始说明。
//
// # 为什么不维护它（业主 2026-10-07 定调：不许把文档改回去）
//
// 从前这个函数按固定模板**整份重写** `mods/README.md`：服务端仓里那份是人工维护的
// （协作者在里面新增了「加载器 zz_mods_gen.go：怎么来的、仓库里为什么是干净形态」等整节），
// 本仓一跑 `modkit install` 就把人家写的节覆盖掉。文档属于**别人写的东西**，生成器没有
// 权力整份覆盖 —— "重算一次把文档改回去"和"重算一次把加载器注释改回去"是同一类事故。
//
// 所以这里选了最保守的一条路（另外一条是标记区方案，见下）：
//   - 文件**不存在** → 写一份初始说明（新整合包/新布局的人靠它知道这个目录由引擎管）；
//   - 文件**已存在** → 一个字节都不动。
//
// 代价（老实说）：阅读者看不到引擎在 README 里写的"本目录由 modkit 管理"这段话——如果那份
// 文件是别人写的、或者写成了别的内容，引擎不会再纠正它。换来的是**任何写者都不可能被生成器
// 覆盖**。之所以不选标记区方案（`<!-- modkit:begin/end -->` + 只替换标记区内）：服务端仓
// 现在这份 README **没有标记**，第一次重算就必须"按现有正文推断该把哪段包进标记区"，
// 而那段正文与生成器模板的 H2 分节并不对应（人工加了整节、也改写了生成器那几段），
// 推断错了就是再次覆盖别人的文字。等哪天有人愿意在 README 里手工放上标记区，再考虑
// "只维护标记区"；在那之前，"文件不存在才创建"是唯一不会伤到人的做法。
//
// 加载器（zz_mods_gen.go）不适用这条：它是**生成物**，本来就该由引擎整份写
// （见 rewriteServerModsGen），所以只有注释文案要跟仓库那份对齐。
func ensureServerModsReadme(moduleDir string) error {
	modsDir := filepath.Join(moduleDir, ServerModsDir)
	target := filepath.Join(modsDir, serverModsDocFile)
	// 先看文件在不在：已存在就立刻返回，**连目录都不建**（不写盘、不触碰现场）。
	if _, statErr := os.Stat(target); statErr == nil {
		return nil
	} else if !os.IsNotExist(statErr) {
		return statErr
	}
	// 到这里说明文件确实不存在：现在才需要保证目录存在。
	if err := os.MkdirAll(modsDir, 0o755); err != nil {
		return err
	}
	return os.WriteFile(target, []byte(serverModsReadmeTemplate()), 0o644)
}

// serverModsReadmeTemplate 是 `mods/README.md` **首次创建**时的内容。
//
// 与加载器不同，这份文档一经写出就归人维护：引擎此后不再改它（见 ensureServerModsReadme）。
func serverModsReadmeTemplate() string {
	return "# mods —— 服务端层 mod 源码（由 modkit 管理）\n\n" +
		"本目录下的每个子目录是一个已安装的服务端 mod 的 Go 包，由\n" +
		"`modkit install` 从 mod 包的 `server/` 层落位而来，**不要手改**：\n" +
		"下一次安装/卸载会按注册表重写。\n\n" +
		"- 每个 mod 目录里的 `.modkit-owner` 是来源标记，卸载靠它确认归属。\n" +
		"- **mod 加载器**是 `mods/zz_mods_gen.go`（由引擎生成，不是手写代码，也不是一份数据清单）：\n" +
		"  它 import 各已装 mod 并调用它们的 `Register()`；即使本目录为空，服务端也编得过。\n" +
		"- 删除某个 mod：用 `modkit uninstall --id <mod-id>`，不要直接删目录。\n\n" +
		"- ⚠ 加载器决定「**本机哪些 mod 被编进服务端程序**」，而它同时进版本库：\n" +
		"  仓库里提交的必须是**干净形态**（没有任何 mod 的合法加载器，谁都不会因为它编不过）；\n" +
		"  本机装了 mod 之后由引擎改写本机这份（装卸会写；启动器编译前还会按本目录再重算一次，\n" +
		"  见 internal/serverbuild 的 syncServerModsGen）。\n" +
		"  所以：**本机那份别当成「仓库该有的内容」提交**（它写着你这台机器装了哪些 mod）。\n\n" +
		"服务端侧的钩子宿主在 `internal/servermod`（钩子点与宿主机操作的实现）。\n\n" +
		"> 维护说明：本文件由**人**维护 —— modkit 只在它不存在时创建，此后一个字节都不改\n" +
		"> （见启动器仓 `internal/modkit/support.go` 的 ensureServerModsReadme）。\n" +
		"> 加载器 `mods/zz_mods_gen.go` 例外：那是生成物，整体由 modkit 写。\n"
}

// installedServerModIDs 列出 mods/ 下真实存在源码的 mod 目录（忽略生成文件与本目录自身的 README）。
func installedServerModIDs(moduleDir string) ([]string, error) {
	modsDir := filepath.Join(moduleDir, ServerModsDir)
	entries, err := os.ReadDir(modsDir)
	if os.IsNotExist(err) {
		return nil, nil
	}
	if err != nil {
		return nil, err
	}
	var ids []string
	for _, e := range entries {
		if !e.IsDir() {
			continue
		}
		name := e.Name()
		if !validID(name) {
			continue
		}
		// 只认"真的是 mod"的目录：有来源标记或组织文件。
		//
		// 为什么需要这道判据：mods/ 下还住着 mods/examples/（示例源码，不是已装 mod）
		// 与历史遗留的 mods/scripts/（规则脚本旧落位目录 —— 2026-10-06 起脚本改到
		// **启动器根**的 mods/，这个子目录只可能来自旧版本，仍然不该被当成 mod）。
		// 不加判据会把 examples 也编译进服务端并生成一条 import —— 那是错的。
		dir := filepath.Join(modsDir, name)
		if fileExists(filepath.Join(dir, serverModOwnerFile)) || fileExists(filepath.Join(dir, ManifestFile)) {
			ids = append(ids, name)
		}
	}
	return sortedUnique(ids), nil
}

// ---------------------------------------------------------------------------
// 生成加载器的**唯一模板**（注释文案的单一真源）
// ---------------------------------------------------------------------------

// serverModsGenHeader 是生成的加载器 `mods/zz_mods_gen.go` 的**文件头注释**，
// 也是这份生成物注释文案的唯一真源 —— install / uninstall / 编译前重算三条路径全都只走
// renderServerModsGen，没有任何第二条拼装路径可以漂移。
//
// # 硬不变量：包声明在全文里**恰好出现一次**（结构保证，2026-10-07 修）
//
// 这条不变量由**类型/结构**保证，不靠人肉对齐字符串：
//   - 本常量（注释头）**只有注释**，一个 `package` 子句都不含；
//   - 包声明单独放在 serverModsGenPackageDecl 里，`package mods` 这七个字在
//     renderServerModsGen 里**只被写一次**；
//   - 空形态正文（serverModsGenEmptyForm）与非空正文（import 块 + RegisterMods 调用）
//     都不含包声明，只能接在那一处包声明之后。
//
// 本次要修的 bug（现场 v1.7.6，装 `odyssey.hardcore` 这类 server 层 mod 时 100% 复现）：
// 从前这个常量**内部就带着 `package mods`**，而非空分支又写了一遍，
// 于是 `mods\zz_mods_gen.go` 第 22 行与第 24 行各有一个 `package mods`：
//
//	mods\zz_mods_gen.go:24:1: syntax error: non-declaration statement outside function body
//	mods\zz_mods_gen.go:26:1: syntax error: imports must appear before other declarations
//
// `go build ./mods/`、`go build ./...` 全部 exit 1（空形态不受影响 —— 那条分支直接返回
// 带包声明的常量，恰好合法，所以"一个 mod 都没装"永远试不出来）。
// 回归守门：TestServerModsGenOnlyOnePackageClause（空 / 1 个 / 2 个 mod 三形态都过
// go/parser）、TestServerModsGen{One,Two}ModGolden（逐字节 golden）、
// TestServerModsGenEndToEndLoaderBuilds（真跑 go build ./mods/）。
//
// # 为什么注释文案必须与"提交进仓库的干净形态"逐字一致
//
// 这份文件**同时进版本库**（不提交的话服务端连 `mods.RegisterMods()` 都没有），而写它的
// 却有两方：本仓的引擎（每次 install/uninstall/编译前重算都会覆盖本机那份）与服务端仓
// 里**人工维护**的那一份。两边的注释文案一旦不一致，就出现"在干净 `mods/` 上重算一次就把
// 服务端仓提交的那份改回生成器固定文案"这种噪音 diff —— 每次有人在服务端仓改了注释，
// 本仓一跑就把他的改动抹掉。所以这里的文案以服务端仓**已提交的干净形态**为准，改动它
// 必须两边一起改（服务端仓 `server/work/dfo-lan/mods/zz_mods_gen.go`）。
//
// 判据不是"看着差不多"，而是逐字节：testdata/servermods_gen_clean.golden 是那份干净形态的
// 逐字节副本，TestServerModsGenCleanFormMatchesCommitted 把"渲染结果 == golden"钉成断言。
// 改文案的正确做法是**同时**改这里与那份 golden（golden 的来历见该文件的 `go:generate` 注记）。
//
// 与注释文案无关的两段（mod 一个都没有 / 有一个或多个）由 renderServerModsGen 拼：
//   - 空：serverModsGenPackageDecl + 空的 `RegisterMods()`（干净形态）；
//   - 非空：serverModsGenPackageDecl + import 块 + 逐个调用 Register() 的 `RegisterMods()`。
const serverModsGenHeader = `// Code generated by modkit. DO NOT EDIT.
//
// 服务端侧的 mod 加载器：把各**已安装**的 mod 包 import 进来，并暴露 RegisterMods()，
// 让服务端在启动时调用它们的 Register()（编译期注册）—— 也就是说，
// 「哪些 mod 被编进这份程序」由这个文件决定。
// 增删 mod 由 ` + "`modkit install/uninstall`" + ` 重写本文件——手工改它会被覆盖。
//
// 仓库里提交的**必须是干净形态**（下面不 import 任何 mod 的合法加载器）：这份文件同时进
// 版本库，只有干净形态才保证「谁 clone 下来都编得过」。本机装了哪些 mod 由引擎写进本机这份：
// 装卸会写，启动器编译前还会按 mods/ 目录现状再重算一次（internal/serverbuild 的
// syncServerModsGen）。所以本机这份被谁推上去、或被本机改乱，都不影响**启动器**的构建；
// 但直接 ` + "`go build ./...`" + `（CI、server/Build-Server.ps1）没有这层重算 —— 一份带着
// "只在本机存在的 mod" 的加载器被推上去，别人全新 clone 立刻编不过：
//
//	mods\zz_mods_gen.go:9:2: package dfolan/mods/<mod-id> is not in std
//
// （模块里找不到该导入路径时，Go 会把它当标准库候选去 GOROOT 找，报错因此长得不像"缺文件"。）
// 所以：**别把本机那份（它写着你这台机器装了哪些 mod）提交/推上去**。真要提交某个 mod，就把
// 它的源码一起入库（` + "`git ls-files server/work/dfo-lan/mods/<mod-id>`" + ` 要有结果）；否则先在
// 启动器里卸载该 mod / 清空本加载器，再提交干净形态。server/Build-Server.ps1 编译前会机械
// 拦这一条（有 git 时中止并报错，没有 git 的解包目录只告警）。
`

// serverModsGenPackageDecl 是加载器的包声明（连其后那个空行）。
//
// 单独提出来，就是为了让"包声明恰好一次"成为**结构事实**：renderServerModsGen 里
// `package mods` 只写这一次，注释头（serverModsGenHeader）里一个都不含。
// v1.7.6 的事故正是"注释常量自带包声明 + 非空分支再写一次"；别再往注释头里放它。
const serverModsGenPackageDecl = "package mods\n\n"

// serverModsGenComment 是**干净形态**（一个 mod 都没装）的加载器全文，与提交进服务端仓的
// `server/work/dfo-lan/mods/zz_mods_gen.go` 逐字节一致。
//
// 由三段按固定顺序拼成：注释头 + 包声明 + 空形态正文。之所以拼而不写成一个大 raw string：
// 注释头必须**不含**包声明（不变量见 serverModsGenHeader 的说明），而包声明必须能同时
// 服务于空/非空两种形态 —— 拼装点是 renderServerModsGen 里唯一那一处。
const serverModsGenComment = serverModsGenHeader + serverModsGenPackageDecl + serverModsGenEmptyForm

// serverModsGenEmptyForm 是"一个 mod 都没有"的正文形态（包声明之后的部分）。
//
// 它**必须**与 serverModsGenComment 里"注释+包声明之后的正文"逐字相同 —— 这两条由
// TestServerModsGenCommentTemplateHasBothForms 逐字节比对，防止有人只改了一边。
const serverModsGenEmptyForm = `// 当前没有已安装的服务端 mod：干净形态，RegisterMods() 什么都不注册。
func RegisterMods() {}
`

// serverModsGenEmptyTail 是空形态正文的**第一行**（注释文案里不会出现它）。
//
// 它现在的唯一用途是**测试定位**：用例靠它把"注释头 + 包声明"那段切出来做逐字节比对
// （support_gen_test.go / modgen_drift_test.go）。生成器**不再**拿它当切点 ——
// v1.7.6 的 bug 就出在"按标记切字符串"这条路上（切完留下的半截里还带着包声明）。
const serverModsGenEmptyTail = "// 当前没有已安装的服务端 mod：干净形态，RegisterMods() 什么都不注册。"

// ---------------------------------------------------------------------------
// 包内容落位（服务端层与资源层共用）
// ---------------------------------------------------------------------------

// pkgItem 是从包里读出来、准备落位的一份内容。
type pkgItem struct {
	rel  string
	data []byte
}

// extractPackageDir 把包内某个目录（含子目录）整体落位到目标目录。
//
// 规则：
//   - 目标目录必须**不存在或为空**才会写（避免把上次残留混进来）；
//   - 逐文件写入，父目录按需创建；
//   - 返回落位的相对路径列表（稳定排序），供注册表登记。
func extractPackageDir(m *Manifest2, srcDir, dstDir string) ([]string, error) {
	pkg, err := OpenPackage(m.pkg, m.fromDir)
	if err != nil {
		return nil, err
	}
	defer pkg.Close()
	members, err := pkg.Members()
	if err != nil {
		return nil, err
	}
	prefix := strings.TrimSuffix(srcDir, "/") + "/"

	var items []pkgItem
	for _, name := range members {
		if !strings.HasPrefix(name, prefix) {
			continue
		}
		rest := strings.TrimPrefix(name, prefix)
		if rest == "" || strings.HasSuffix(name, "/") {
			continue
		}
		r, _, err := pkg.Open(name)
		if err != nil {
			return nil, err
		}
		data, readErr := io.ReadAll(r)
		r.Close()
		if readErr != nil {
			return nil, readErr
		}
		items = append(items, pkgItem{rel: rest, data: data})
	}
	if len(items) == 0 {
		return nil, fmt.Errorf("包内 %s 目录下没有文件", srcDir)
	}

	// 先把根目录建好，再逐个文件写；每级父目录都走 ensureDirChain。
	//
	// 为什么不用一次 os.MkdirAll：实测某些受管目录上"一次建多层嵌套"会被拒，
	// 而"逐级单独建、已存在即跳过"可以成功。语义一样，但对受限目录更稳。
	if err := ensureDirChain(dstDir); err != nil {
		return nil, err
	}
	// 先做包名门禁：所有 mod 必须声明同一个包名 modpkg。
	//
	// 这条门禁**不随别名改动而放宽**：别名只改生成器里的引用名，包名仍然是统一的那一个。
	// 反过来，如果这里允许各 mod 各写各的包名，"装够 2 个才知道撞名"就会退化成
	// 编译期才发现的问题，门禁的价值（动盘之前拦下）就没了。
	if err := validateModPackageNames(m.ID, items); err != nil {
		return nil, err
	}
	var rels []string
	for _, it := range items {
		target := filepath.Join(dstDir, filepath.FromSlash(it.rel))
		if err := ensureDirChain(filepath.Dir(target)); err != nil {
			return nil, err
		}
		data := it.data
		if err := writeFileAtomic(target, func(w io.Writer) error {
			_, err := w.Write(data)
			return err
		}); err != nil {
			return nil, err
		}
		rels = append(rels, it.rel)
	}
	return sortedUnique(rels), nil
}

// ensureDirChain 逐级创建目录链（自顶向下），已存在的层级跳过。
//
// 与 os.MkdirAll 的区别：对每一级单独 Mkdir 并容忍"已存在"，
// 因此在"层层新建会被拒、逐级创建可以"的受限目录上也能成功。
func ensureDirChain(dir string) error {
	if dir == "" || dir == "." {
		return nil
	}
	clean := filepath.Clean(dir)
	if st, statErr := os.Stat(clean); statErr == nil {
		if st.IsDir() {
			return nil
		}
		return fmt.Errorf("%s 已存在但不是目录", clean)
	}
	parent := filepath.Dir(clean)
	if parent != clean {
		if err := ensureDirChain(parent); err != nil {
			return err
		}
	}
	if err := os.Mkdir(clean, 0o755); err != nil {
		if st, statErr := os.Stat(clean); statErr == nil && st.IsDir() {
			return nil // 竞态：别人先建好了
		}
		return err
	}
	return nil
}

// copyFileAtomic 复制一个普通文件到目标（原子写）。
func copyFileAtomic(src, dst string) error {
	in, err := os.Open(src)
	if err != nil {
		return err
	}
	defer in.Close()
	if err := os.MkdirAll(filepath.Dir(dst), 0o755); err != nil {
		return err
	}
	return writeFileAtomic(dst, func(w io.Writer) error {
		_, err := io.Copy(w, in)
		return err
	})
}

// removeEmptyDirsUnder 自底向上删除空目录（卸载服务端层后清理 mods/<id> 残留）。
func removeEmptyDirsUnder(root string) {
	_ = filepath.WalkDir(root, func(p string, d fs.DirEntry, err error) error {
		return err
	})
	var dirs []string
	_ = filepath.WalkDir(root, func(p string, d fs.DirEntry, err error) error {
		if err != nil {
			return nil
		}
		if d.IsDir() && p != root {
			dirs = append(dirs, p)
		}
		return nil
	})
	// 深度优先：先删深的
	for i := len(dirs) - 1; i >= 0; i-- {
		_ = os.Remove(dirs[i]) // 非空会失败，正好保留
	}
}

// ---------------------------------------------------------------------------
// 基础小工具（v1/v2 共用）
// ---------------------------------------------------------------------------

func sha256Hex(b []byte) string {
	h := sha256.Sum256(b)
	return hex.EncodeToString(h[:])
}

func fileSize(p string) (int64, error) {
	st, err := osStat(p)
	if err != nil {
		return 0, err
	}
	return st.Size(), nil
}

func osStat(p string) (fs.FileInfo, error) { return os.Stat(p) }

// fileHasContent 报告文件内容是否已经等于期望值（用于幂等写盘）。
func fileHasContent(p, want string) (bool, error) {
	b, err := os.ReadFile(p)
	if os.IsNotExist(err) {
		return false, nil
	}
	if err != nil {
		return false, err
	}
	return string(b) == want, nil
}

// cleanLayerSource 把清单里的 source（以 zip 根为基准的相对路径）与层目录拼起来。
func cleanLayerSource(layer, source string) string {
	s := strings.TrimPrefix(source, "./")
	if strings.HasPrefix(s, LayerDir(layer)+"/") {
		return s // 清单里已经写了层前缀，按原样用
	}
	return path.Join(LayerDir(layer), s)
}

// ModPackageName 是所有服务端 mod 必须使用的包名。
//
// 为什么固定：**所有 mod 都叫 modpkg**，生成器就不必去猜每个 mod 的包名 —— 猜错或各写各的
// 都会让加载器编不过。包名统一之后，加载器侧只需解决"同一个文件里 import 两个同名包"：
// 0/1 个 mod 用默认 import（引用名就是 modpkg）；**≥2 个 mod 时每一条 import 都带显式别名**，
// RegisterMods() 按别名调用（见 renderServerModsGen 与 serverModGoImportAlias）。
// 别名把"包名"与"本文件里的引用名"解耦，于是"包名统一"与"多 mod 共存"不再矛盾。
//
// 也正因为要能被 import，mod 包**不能**是 package main
// （Go 会报 "import ... is a program, not an importable package"）。
const ModPackageName = "modpkg"

// validateModPackageNames 校验 mod 的 Go 文件都声明了 ModPackageName。
//
// 只做机械检查（找 `package X` 行），不解析语法——语法正确性交给 go 编译器。
func validateModPackageNames(modID string, items []pkgItem) error {
	sawGo := false
	for _, it := range items {
		if !strings.HasSuffix(strings.ToLower(it.rel), ".go") {
			continue
		}
		sawGo = true
		name, ok := filePackageClause(it.data)
		if !ok {
			return fmt.Errorf("mod %s 的 %s 没有 package 声明：每个 .go 文件都必须以 `package %s` 开头",
				modID, it.rel, ModPackageName)
		}
		if name != ModPackageName {
			hint := ""
			if name == "main" {
				hint = "（package main 是**程序**，Go 不允许 import：会报 “is a program, not an importable package”）"
			}
			return fmt.Errorf("mod %s 的 %s 声明了 `package %s`，必须是 `package %s`%s",
				modID, it.rel, name, ModPackageName, hint)
		}
	}
	if !sawGo {
		return fmt.Errorf("mod %s 的 server 层没有任何 .go 文件", modID)
	}
	return nil
}

// filePackageClause 从 Go 源文件里取出 package 子句的名字。
func filePackageClause(data []byte) (string, bool) {
	for _, raw := range strings.Split(string(data), "\n") {
		line := strings.TrimSpace(raw)
		if line == "" || strings.HasPrefix(line, "//") {
			continue
		}
		if !strings.HasPrefix(line, "package ") {
			// package 子句必须是第一个非注释、非空行；还没遇到就不是合法文件。
			return "", false
		}
		name := strings.TrimSpace(strings.TrimPrefix(line, "package "))
		if i := strings.IndexAny(name, " \t\r/"); i >= 0 {
			name = name[:i]
		}
		return name, name != ""
	}
	return "", false
}
