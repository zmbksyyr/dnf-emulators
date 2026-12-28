package modkit

// support_gen_loader_test.go —— 加载器生成物的**语法级**守门（2026-10-07，v1.7.7）。
//
// 事故（现场可 100% 复现）：装 server 层 mod（已装 mod 数 ≥1）时 renderServerModsGen 生成的文件
// 里有**两处** `package mods` —— 注释常量内部自带一处，非空分支又写一处。于是
//
//	mods\zz_mods_gen.go:24:1: syntax error: non-declaration statement outside function body
//	mods\zz_mods_gen.go:26:1: syntax error: imports must appear before other declarations
//
// `go build ./mods/` 与 `go build ./...` 全部 exit 1，服务端整个编不过；而"一个 mod 都没装"的
// 空形态恰好合法（那条分支直接返回带包声明的常量），所以不装 mod 的人永远试不出来。
//
// 修法见 support.go 的 serverModsGenHeader 注释：注释头与包声明拆分，`package mods` 在
// renderServerModsGen 里只被写一次 —— 不变量由**结构**保证，不再靠切字符串。
//
// 本文件补三件事（从前那套守门 support_gen_test.go / modgen_drift_test.go 只做子串/前缀比对，
// 双包声明照样全绿 —— 它们比的是"注释文案有没有被改回去"，没人解析过产物）：
//
//	① 非空形态（1 个 / 2 个 mod）的**逐字节 golden**（含注释头、import 行、RegisterMods 调用顺序）；
//	② 解析级护栏：空 / 1 个 / 2 个形态都过 go/parser(ParseComments)，且 `package` 子句恰好一条；
//	③ 端到端：假模块里真跑 `go build ./mods/` —— 好形态 exit 0，v1.7.6 的坏形态必须失败
//	   （证明编译判据不恒真；找不到 Go 工具链时退化为 go/parser + go/types，见
//	   loaderFormTypeCheck 与 TestServerModsGenEndToEndLoaderBuilds 的说明）。

import (
	"context"
	"errors"
	"fmt"
	"go/ast"
	"go/parser"
	"go/scanner"
	"go/token"
	"go/types"
	"os"
	"path/filepath"
	"regexp"
	"strings"
	"testing"
	"time"
)

const (
	// goldenOneModPath / goldenTwoModsPath / goldenThreeModsPath 是本包 testdata 里的逐字节基准。
	goldenOneModPath    = "testdata/servermods_gen_one_mod.golden"
	goldenTwoModsPath   = "testdata/servermods_gen_two_mods.golden"
	goldenThreeModsPath = "testdata/servermods_gen_three_mods.golden"
	// goldenOneModID 就是本次现场那个 mod（装上它之后服务端编不过）。
	goldenOneModID = "odyssey.hardcore"
	// goldenTwoModIDs 有意**逆序**传入：产物必须按稳定排序，115us- 那份要排在前面。
	goldenTwoModIDA = "115us-devpack-pvf"
	goldenTwoModIDB = "odyssey.hardcore"
	// goldenThreeModIDs 同样逆序传入，且三条各压一种清洗形态：
	//   "115us-devpack-pvf" → 数字开头 + 连字符；"another-one" → 连字符；"odyssey.hardcore" → 点。
	goldenThreeModIDA = "115us-devpack-pvf"
	goldenThreeModIDB = "another-one"
	goldenThreeModIDC = "odyssey.hardcore"

	// oneModGoldenSHA256 是 **v1.7.7 原样**的单 mod golden 摘要（2026-10-07 改动前实测）。
	//
	// 钉它的理由：本次修"多 server mod 共存"时，0 个 / 1 个 mod 的产物必须**逐字节不变** ——
	// 已经装了 1 个 mod 的机器上那份加载器是启动器自己写的，改它就是凭空制造一次 diff。
	// 这条摘要因此是"1 个 mod 未受影响"的回归锚点：golden 内容真的动了，这里先红。
	oneModGoldenSHA256 = "e31b4a8e71a17d7ca145f148f45c3adb849934429a20c539191a88c0af115562"
)

// aliasRE 是合法 Go 标识符的判据（别名必须匹配它）。
var aliasRE = regexp.MustCompile(`^[A-Za-z_][A-Za-z0-9_]*$`)

// loaderFormGuard 是加载器产物的解析级护栏：返回 nil 表示"这份产物是合法且干净的 Go 文件"。
//
// 三条判据缺一不可：
//   - go/parser 带 ParseComments 解析**无错误**（双包声明在这里必然报错）；
//   - AST 里确实是一个名为 mods 的包；
//   - 文本里 `package mods` 恰好 1 次，且 `package` 开头的行恰好 1 条。
//
// 第 3 条是"重复包声明"这件事的直接判据，前两条是它的解析级背书：只要哪天真出现第二处包
// 声明（无论写在同一行还是被注释掉一半），这里就红。
func loaderFormGuard(src string) error {
	fset := token.NewFileSet()
	f, err := parser.ParseFile(fset, serverModsGenFile, src, parser.ParseComments)
	if err != nil {
		return fmt.Errorf("go/parser 解析失败：%w", err)
	}
	if f.Name == nil || f.Name.Name != "mods" {
		return fmt.Errorf("AST 里的包名不是 mods：%v", f.Name)
	}
	if n := strings.Count(src, "package mods"); n != 1 {
		return fmt.Errorf("源码里 `package mods` 出现 %d 次，必须恰好 1 次"+
			"（v1.7.6 的重复包声明就是这一条）", n)
	}
	if lines := packageClauseLines(src); len(lines) != 1 {
		return fmt.Errorf("源码里有 %d 条 `package` 子句，必须恰好 1 条：%v", len(lines), lines)
	}
	return nil
}

// packageClauseRe 匹配"行首就是 package 子句"的行（行内注释不算）。
var packageClauseRe = regexp.MustCompile(`(?m)^[ \t]*package[ \t]+\w+`)

// packageClauseLines 返回源码里所有 package 子句所在的整行（用于报错时给出证据）。
func packageClauseLines(src string) []string {
	return packageClauseRe.FindAllString(src, -1)
}

// loaderFormTypeCheck 是"没有 Go 工具链"时对真实编译的替代判据：go/types 类型检查。
//
// 口径按任务书：Importer 传 nil ⇒ 允许报"找不到包 / 不能 import"这类**依赖**错误，
// 但语法级错误（scanner.ErrorList、syntax error）一律算失败。这样"双包声明"这类
// 语法事故依然会被拦住，不会因为本机没有工具链就静默放过。
func loaderFormTypeCheck(t *testing.T, label, src string) {
	t.Helper()
	fset := token.NewFileSet()
	f, err := parser.ParseFile(fset, serverModsGenFile, src, parser.ParseComments)
	if err != nil {
		t.Fatalf("%s：go/parser 解析失败（替代判据第一关就红）：%v", label, err)
	}
	var collected []error
	conf := types.Config{
		Importer: nil, // 故意不给 importer：缺包是允许的，语法错不允许
		Error:    func(e error) { collected = append(collected, e) },
	}
	_, _ = conf.Check("dfolan/mods", fset, []*ast.File{f}, nil)
	for _, e := range collected {
		var list scanner.ErrorList
		msg := e.Error()
		if errors.As(e, &list) || strings.Contains(msg, "syntax error") {
			t.Fatalf("%s：go/types 报出语法级错误（替代判据不允许）：%v", label, e)
		}
		t.Logf("%s：go/types 允许的依赖级错误（Importer=nil）：%v", label, e)
	}
}

// legacyV176Render 复刻 v1.7.6 的拼装逻辑 —— 也就是本次事故的**现场产物**。
//
// 它故意保留旧写法：拿 serverModsGenEmptyTail 把注释头切一刀，再补一次 "package mods"。
// 修好之后注释头已不含包声明，但这段旧逻辑照旧会拼出"两处 package mods"，
// 正好用来证明护栏与编译判据都**不是恒真**。
func legacyV176Render(modIDs []string) string {
	ids := sortedUnique(modIDs)
	if len(ids) == 0 {
		return serverModsGenComment
	}
	head := serverModsGenComment
	if i := strings.Index(head, serverModsGenEmptyTail); i >= 0 {
		head = head[:i]
	}
	var b strings.Builder
	b.WriteString(head)
	b.WriteString("package mods\n\n")
	b.WriteString("import (\n")
	for _, id := range ids {
		b.WriteString(fmt.Sprintf("\t%q\n", ServerModImportPath(id)))
	}
	b.WriteString(")\n\n")
	b.WriteString("// RegisterMods 按稳定顺序调用每个 mod 的注册入口。\n")
	b.WriteString("// 服务端在完成配置与存储初始化之后、开始监听之前调用它。\n")
	b.WriteString("func RegisterMods() {\n")
	for range ids {
		b.WriteString(fmt.Sprintf("\t%s.%s()\n", ModPackageName, serverModRegisterFunc))
	}
	b.WriteString("}\n")
	return b.String()
}

// loadGolden 读逐字节基准（CRLF 检出时只归一换行，比的是内容）。
func loadGolden(t *testing.T, rel string) string {
	t.Helper()
	b, err := os.ReadFile(rel)
	if err != nil {
		t.Fatalf("读不到 golden（%s）：%v", rel, err)
	}
	return normalizeEOL(string(b))
}

// TestServerModsGenOneModGolden：装 1 个 mod（本次现场那个 odyssey.hardcore）时的加载器，
// 必须与 testdata/servermods_gen_one_mod.golden **逐字节**相同。
//
// 这是"非空形态"唯一被钉死的形态：注释头、包声明、import 行、RegisterMods() 的调用顺序
// 全都在那份 golden 里；任何人改了其中任何一字节（含多写一个 package mods）都会红。
func TestServerModsGenOneModGolden(t *testing.T) {
	want := loadGolden(t, goldenOneModPath)
	got := renderServerModsGen([]string{goldenOneModID})
	if got != want {
		t.Fatalf("单 mod 形态与 golden 不一致：\n--- 生成器（%d 字节）---\n%s\n--- golden（%d 字节）---\n%s\n--- 首个差异 ---\n%s",
			len(got), got, len(want), want, firstDiff(got, want))
	}
	if err := loaderFormGuard(got); err != nil {
		t.Fatalf("单 mod 产物没过解析护栏：%v\n%s", err, got)
	}

	// 落盘路径也必须一字不差（renderServerModsGen 与写盘之间不该有第二个拼装点）。
	module := t.TempDir()
	if err := os.MkdirAll(filepath.Join(module, ServerModsDir), 0o755); err != nil {
		t.Fatal(err)
	}
	changed, err := rewriteServerModsGen(module, []string{goldenOneModID})
	if err != nil || !changed {
		t.Fatalf("单 mod 形态应当写盘：changed=%v err=%v", changed, err)
	}
	onDisk, err := os.ReadFile(filepath.Join(module, ServerModsDir, serverModsGenFile))
	if err != nil {
		t.Fatal(err)
	}
	if string(onDisk) != want {
		t.Fatalf("落盘的单 mod 形态与 golden 不一致：\n%s", onDisk)
	}
	// 幂等：内容没变就不该写盘。
	if changed, err := rewriteServerModsGen(module, []string{goldenOneModID}); err != nil || changed {
		t.Fatalf("单 mod 形态应当幂等：changed=%v err=%v", changed, err)
	}
	// 从非空退回空形态也要能写（卸载路径）。
	if _, err := rewriteServerModsGen(module, nil); err != nil {
		t.Fatal(err)
	}
	back, err := os.ReadFile(filepath.Join(module, ServerModsDir, serverModsGenFile))
	if err != nil {
		t.Fatal(err)
	}
	if string(back) != renderServerModsGen(nil) {
		t.Fatalf("清空后应回到干净形态：\n%s", back)
	}
	if err := loaderFormGuard(string(back)); err != nil {
		t.Fatalf("清空后的产物没过解析护栏：%v", err)
	}
}

// TestServerModsGenTwoModsGolden：装 2 个 mod 的形态（逐字节钉死），
// 同时钉住两条：① 按稳定排序输出（传入顺序是逆序，产物里 115us-… 必须排在 odyssey.… 前面）；
// ② **每一条 import 都带显式别名**，RegisterMods() 按别名调用各自的 Register()。
//
// ② 是 2026-10-07 本次修复的核心（"多 server 层 mod 共存"）：所有 mod 都声明
// `package modpkg`，默认 import 两个就会 `modpkg redeclared in this block`，
// `go build ./mods/` 直接 exit 1。别名把"包名"与"本文件里的引用名"解耦。
// 真编译闭环见 TestServerModsGenMultiModLoaderBuilds（含旧形态必红的反向证据）。
func TestServerModsGenTwoModsGolden(t *testing.T) {
	want := loadGolden(t, goldenTwoModsPath)
	got := renderServerModsGen([]string{goldenTwoModIDB, goldenTwoModIDA}) // 逆序传入
	if got != want {
		t.Fatalf("双 mod 形态与 golden 不一致：\n--- 生成器（%d 字节）---\n%s\n--- golden（%d 字节）---\n%s\n--- 首个差异 ---\n%s",
			len(got), got, len(want), want, firstDiff(got, want))
	}
	if err := loaderFormGuard(got); err != nil {
		t.Fatalf("双 mod 产物没过解析护栏：%v\n%s", err, got)
	}
	ia := strings.Index(got, ServerModImportPath(goldenTwoModIDA))
	ib := strings.Index(got, ServerModImportPath(goldenTwoModIDB))
	if ia < 0 || ib < 0 || ia > ib {
		t.Fatalf("import 顺序不是稳定排序（%s 应在 %s 之前）：%d / %d\n%s",
			goldenTwoModIDA, goldenTwoModIDB, ia, ib, got)
	}
	assertAliasedImports(t, got, []string{goldenTwoModIDA, goldenTwoModIDB})
}

// TestServerModsGenThreeModsGolden：装 3 个 mod 的形态（逐字节钉死）。
//
// 3 个比 2 个多验一件事：别名宽度不同时的**行内对齐**（`mod_another_one` 与
// `mod_115us_devpack_pvf` 长度不同），以及"三个别名互不相同"在真实产物里成立。
// 传参顺序刻意打乱（A、B、C 的逆序 + 重复），产物必须只有稳定排序的那一份。
func TestServerModsGenThreeModsGolden(t *testing.T) {
	want := loadGolden(t, goldenThreeModsPath)
	got := renderServerModsGen([]string{goldenThreeModIDC, goldenThreeModIDB, goldenThreeModIDA, goldenThreeModIDC})
	if got != want {
		t.Fatalf("三 mod 形态与 golden 不一致：\n--- 生成器（%d 字节）---\n%s\n--- golden（%d 字节）---\n%s\n--- 首个差异 ---\n%s",
			len(got), got, len(want), want, firstDiff(got, want))
	}
	if err := loaderFormGuard(got); err != nil {
		t.Fatalf("三 mod 产物没过解析护栏：%v\n%s", err, got)
	}
	// 去重也要生效：上面传了两次 goldenThreeModIDC，产物里它只该出现一次 import。
	if n := strings.Count(got, ServerModImportPath(goldenThreeModIDC)); n != 1 {
		t.Fatalf("重复传入的 mod 应被去重（%s 出现 %d 次）：\n%s", goldenThreeModIDC, n, got)
	}
	assertAliasedImports(t, got, []string{goldenThreeModIDA, goldenThreeModIDB, goldenThreeModIDC})

	// 落盘路径同样逐字节（render 与写盘之间不该有第二个拼装点），并顺手验幂等。
	module := t.TempDir()
	if err := os.MkdirAll(filepath.Join(module, ServerModsDir), 0o755); err != nil {
		t.Fatal(err)
	}
	if _, err := rewriteServerModsGen(module, []string{goldenThreeModIDC, goldenThreeModIDB, goldenThreeModIDA}); err != nil {
		t.Fatal(err)
	}
	onDisk, err := os.ReadFile(filepath.Join(module, ServerModsDir, serverModsGenFile))
	if err != nil {
		t.Fatal(err)
	}
	if string(onDisk) != want {
		t.Fatalf("落盘的三 mod 形态与 golden 不一致：\n%s", onDisk)
	}
	if changed, err := rewriteServerModsGen(module, []string{goldenThreeModIDA, goldenThreeModIDB, goldenThreeModIDC}); err != nil || changed {
		t.Fatalf("三 mod 形态应当幂等：changed=%v err=%v", changed, err)
	}
	// 从 3 个退回 1 个：必须回到**单 mod 的默认 import 形态**（不是别名形态）。
	if _, err := rewriteServerModsGen(module, []string{goldenOneModID}); err != nil {
		t.Fatal(err)
	}
	back, err := os.ReadFile(filepath.Join(module, ServerModsDir, serverModsGenFile))
	if err != nil {
		t.Fatal(err)
	}
	if string(back) != renderServerModsGen([]string{goldenOneModID}) {
		t.Fatalf("退回 1 个 mod 时应回到单 mod 形态：\n%s", back)
	}
	if strings.Contains(string(back), "mod_odyssey_hardcore") {
		t.Fatalf("1 个 mod 不该出现别名（v1.7.7 形态必须逐字节保持）：\n%s", back)
	}
}

// assertAliasedImports 断言"≥2 个 mod"的产物里每个 mod 都以显式别名 import，
// 且 RegisterMods() 按同一批别名逐条调用 —— 别名与调用顺序都必须来自稳定排序。
//
// 注意别名与 import 路径之间是**行内对齐**（`mod_another_one      "…"`，宽度随最长别名变），
// 所以这里按空白切分比较，而不是死比一个空格 —— 否则改对齐宽度就会假红。
func assertAliasedImports(t *testing.T, src string, ids []string) {
	t.Helper()
	aliases := serverModGoImportAlias(ids)
	seen := map[string]bool{}
	for _, id := range sortedUnique(ids) {
		alias := aliases[id]
		if !aliasRE.MatchString(alias) {
			t.Errorf("别名 %q（mod %s）不是合法 Go 标识符", alias, id)
		}
		if seen[alias] {
			t.Errorf("别名 %q 在两个 mod 上重复（Go 会拒绝）", alias)
		}
		seen[alias] = true

		if !hasAliasedImportLine(src, alias, ServerModImportPath(id)) {
			t.Errorf("产物里缺少别名的 import 行（alias=%q path=%q，任意空白分隔即可）：\n%s",
				alias, ServerModImportPath(id), src)
		}
		if want := alias + "." + serverModRegisterFunc + "()"; !strings.Contains(src, want) {
			t.Errorf("产物里缺少按别名的调用 %q：\n%s", want, src)
		}
	}
	// 逆序传入也要得到同一份字节（顺序只由 sortedUnique 决定）。
	reversed := make([]string, len(ids))
	for i, id := range ids {
		reversed[len(ids)-1-i] = id
	}
	if a, b := renderServerModsGen(ids), renderServerModsGen(reversed); a != b {
		t.Errorf("逆序传入产生了不同产物：\n--- 正序 ---\n%s\n--- 逆序 ---\n%s", a, b)
	}
}

// hasAliasedImportLine 判断产物里是否存在 `alias<任意空白>"path"` 这样一条 import 行。
func hasAliasedImportLine(src, alias, importPath string) bool {
	want := fmt.Sprintf("%q", importPath)
	for _, line := range strings.Split(src, "\n") {
		fields := strings.Fields(strings.TrimSpace(line))
		if len(fields) == 2 && fields[0] == alias && fields[1] == want {
			return true
		}
	}
	return false
}

// TestServerModsGenOneModUnchangedSinceV177：1 个 mod 的产物**逐字节等于 v1.7.7 原样**。
//
// 三层判据，缺一不可：
//   - 与 golden 逐字节相同（golden 本身没人改过，摘要见下一条）；
//   - golden 的 sha256 等于 oneModGoldenSHA256（改动前实测值）；
//   - 内容里**没有**任何别名（1 个 mod 不需要别名，形态不许漂移）。
func TestServerModsGenOneModUnchangedSinceV177(t *testing.T) {
	want := loadGolden(t, goldenOneModPath)
	got := renderServerModsGen([]string{goldenOneModID})
	if got != want {
		t.Fatalf("1 个 mod 的产物变了（v1.7.7 形态必须逐字节保持）：\n--- 生成器 ---\n%s\n--- golden ---\n%s\n--- 首个差异 ---\n%s",
			got, want, firstDiff(got, want))
	}
	if sum := sha256Hex([]byte(want)); sum != oneModGoldenSHA256 {
		t.Fatalf("testdata 里的单 mod golden 被改动了：sha256=%s，v1.7.7 原样=%s", sum, oneModGoldenSHA256)
	}
	if strings.Contains(got, "mod_odyssey_hardcore") {
		t.Fatalf("1 个 mod 不该出现别名：\n%s", got)
	}
	if !strings.Contains(got, ModPackageName+"."+serverModRegisterFunc+"()") {
		t.Fatalf("1 个 mod 应保持默认 import + 按包名调用：\n%s", got)
	}
}

// TestServerModGoImportAlias 是别名函数的**纯函数**单测：合法性 / 互不相同 / 确定性 / 去重。
//
// 判据分四组，全部只调 serverModGoImportAlias，不碰磁盘、不碰编译：
//
//	a. 每个别名匹配 ^[A-Za-z_][A-Za-z0-9_]*$（Go 标识符）；
//	b. 同一批里**互不相同**（撞名必须被 _2/_3 去重掉）；
//	c. 确定性：同一输入跑两次结果完全相同（map 遍历顺序不得参与）；
//	d. 键覆盖原样传入的每个**非空** id（空串由 sortedUnique 过滤，不作键）。
func TestServerModGoImportAlias(t *testing.T) {
	// 撞名是**必然**会遇到的：清洗 + 小写之后，下面 5 个 id 会塌成同一个 mod_a_b。
	clash := []string{"a-b", "a.b", "A-B", "a b", "a_b"}
	groups := [][]string{
		{"odyssey.hardcore"},
		{"115us-devpack-pvf", "another-one", "odyssey.hardcore"},
		{"a", "b"},
		clash,
		{"1abc", "2def", "9"},
		{"", "空", "中文 id", "mod"},
		{"x-y.z", "x_y_z", "x y z", "X.Y-Z"},
		{"same", "same", "same"},    // 完全重复的 id：sortedUnique 先把它压成一个
		{"_lead", "-lead", ".lead"}, // 清洗后都以 _ 开头：_ 是合法首字符
		{"A", "a"},                  // 大小写不同、清洗后同为 mod_a ⇒ 必须去重
		{},
	}
	for gi, ids := range groups {
		t.Run(fmt.Sprintf("组%d", gi), func(t *testing.T) {
			got := serverModGoImportAlias(ids)
			// (d) 键覆盖：**非空**的每个 id 都要有别名；空串不属于 mod id，由 sortedUnique 丢掉。
			for _, id := range ids {
				if id == "" {
					continue
				}
				if _, ok := got[id]; !ok {
					t.Errorf("别名表缺少 mod id %q", id)
				}
			}
			if _, ok := got[""]; ok {
				t.Errorf("空 id 不该出现在别名表里（sortedUnique 已过滤）：%v", got)
			}
			// (a)(b) 合法且互不相同。
			seen := map[string]string{}
			for _, id := range sortedUnique(ids) {
				alias := got[id]
				if !aliasRE.MatchString(alias) {
					t.Errorf("id %q 的别名 %q 不是合法 Go 标识符", id, alias)
				}
				if prev, dup := seen[alias]; dup {
					t.Errorf("别名撞车：%q 同时给了 %q 与 %q", alias, prev, id)
				}
				seen[alias] = id
			}
			// (c) 确定性：再跑一次必须一模一样；逆序传入也一样。
			again := serverModGoImportAlias(ids)
			if len(again) != len(got) {
				t.Fatalf("两次调用条目数不同：%d vs %d", len(got), len(again))
			}
			for id, alias := range got {
				if again[id] != alias {
					t.Errorf("不确定：id %q 两次得到 %q 与 %q", id, alias, again[id])
				}
			}
			reversed := make([]string, len(ids))
			for i, id := range ids {
				reversed[len(ids)-1-i] = id
			}
			for id, alias := range serverModGoImportAlias(reversed) {
				if got[id] != alias {
					t.Errorf("逆序传入改变了结果：id %q → %q（正序 %q）", id, alias, got[id])
				}
			}
		})
	}

	// 撞名去重的**具体形状**也要钉住（否则"能过合法性检查"可能只是碰巧没撞上）。
	//
	// clash 去重后是 **5 个不同 id**（"a b"、"a-b"、"a.b"、"A-B"、"a_b"）—— 大小写/分隔符
	// 都不同，所以 sortedUnique 不会合并它们；但清洗会把它们**全塌到 mod_a_b**
	// （serverModGoPackageName 统一小写 + 非标识符字符换 _）。
	// 稳定排序（sort.Strings 按字节）："A-B"(0x41) < "a b"(0x61 0x20) < "a-b"(0x61 0x2d)
	// < "a.b"(0x61 0x2e) < "a_b"(0x61 0x5f) ⇒ 第一个拿原名 mod_a_b，其余依次 _2…_5。
	t.Run("撞名形态", func(t *testing.T) {
		got := serverModGoImportAlias(clash)
		exp := []string{"mod_a_b", "mod_a_b_2", "mod_a_b_3", "mod_a_b_4", "mod_a_b_5"}
		seen := map[string]int{}
		for _, id := range sortedUnique(clash) {
			seen[got[id]]++
		}
		if len(seen) != len(exp) {
			t.Fatalf("去重后的别名集合不对：%v（期望 %v）", seen, exp)
		}
		for _, want := range exp {
			if seen[want] != 1 {
				t.Fatalf("别名 %q 出现 %d 次，期望 1 次（完整结果 %v）", want, seen[want], seen)
			}
		}
		// 排序第一的那条必须拿**原名**（不是 _2）：这是"第一个用原名"规则的直接判据。
		if got["A-B"] != "mod_a_b" {
			t.Fatalf("排序第一的 id 应拿原名 mod_a_b，实际 %q（完整结果 %v）", got["A-B"], got)
		}
	})

	// 具体个例（也是任务书点名的输入）：数字开头 / 中文 / 标点都要兜住。
	t.Run("个例", func(t *testing.T) {
		cases := []string{"a-b", "a.b", "A-B", "1abc", "中文", "  ", "a/b\\c", "😀", "mod_"}
		got := serverModGoImportAlias(cases)
		for _, id := range cases {
			if !aliasRE.MatchString(got[id]) {
				t.Errorf("id %q 得到非法别名 %q", id, got[id])
			}
		}
		// "清洗后为空"这条兜底要**直接问基名函数**：空串/纯空白进不了别名表
		// （sortedUnique 先过滤），所以不能拿 map[""] 来验 —— 那只会得到一个零值空串。
		for _, id := range []string{"", "  ", "!!!", "中"} {
			base := serverModGoPackageName(id)
			if !aliasRE.MatchString(base) {
				t.Errorf("id %q 的基名不合法：%q", id, base)
			}
			if !strings.HasPrefix(base, "mod_") {
				t.Errorf("id %q 的基名丢了 mod_ 前缀：%q（前缀必须兜住空/纯标点）", id, base)
			}
		}
		// 中文 id：清洗成下划线串之后仍必须有 mod_ 前缀（否则可能只剩一串 _，虽合法但没法读）。
		if !strings.HasPrefix(got["中文"], "mod_") {
			t.Errorf("中文 id 的别名丢了 mod_ 前缀：%q", got["中文"])
		}
		// 数字开头：前缀兜住 Go "标识符不能以数字开头"。
		if !strings.HasPrefix(got["1abc"], "mod_") {
			t.Errorf("数字开头 id 的别名丢了 mod_ 前缀：%q", got["1abc"])
		}
		// emoji 与斜杠也会被清洗成 _，别名照样是合法标识符。
		if got["😀"] == "" || got["a/b\\c"] == "" {
			t.Errorf("标点/emoji id 没得到别名：%v", got)
		}
	})
}

// TestServerModsGenOnlyOnePackageClause 是本次真正的护栏：**每一种形态**的产物都要过
// go/parser(ParseComments)，且 `package` 子句恰好一条。
//
// 能拦住的失败：任何"重复包声明"（本 bug）、"包声明被注释掉"、"漏了包声明"、
// "非声明语句出现在函数外"（旧报错的另一半）—— 这些在 go/parser 这一关就红，
// 不需要真编译，CI 里跑得也快。
func TestServerModsGenOnlyOnePackageClause(t *testing.T) {
	cases := []struct {
		name string
		ids  []string
	}{
		{"空形态（一个 mod 都没装）", nil},
		{"空切片", []string{}},
		{"1 个 mod", []string{goldenOneModID}},
		{"2 个 mod", []string{goldenTwoModIDB, goldenTwoModIDA}},
		{"2 个 mod（重复 id，应去重）", []string{goldenOneModID, goldenOneModID}},
		{"3 个 mod（含空串，应被丢掉）", []string{"", goldenOneModID, goldenTwoModIDA, "z.last"}},
	}
	for _, tc := range cases {
		src := renderServerModsGen(tc.ids)
		if err := loaderFormGuard(src); err != nil {
			t.Errorf("%s：护栏报错：%v\n%s", tc.name, err, src)
			continue
		}
		// 再去掉大小写/空白的干扰，直接数一遍 package mods：必须是 1。
		if n := strings.Count(src, "package mods"); n != 1 {
			t.Errorf("%s：package mods 出现 %d 次（必须 1 次）", tc.name, n)
		}
		// 非空形态必须真的 import 了 mod（别把"没 import"当成"通过了"）。
		if len(sortedUnique(tc.ids)) > 0 && !strings.Contains(src, "import (") {
			t.Errorf("%s：非空形态缺少 import 块：\n%s", tc.name, src)
		}
		// 空形态不许留下 import 块。
		if len(sortedUnique(tc.ids)) == 0 && strings.Contains(src, "import (") {
			t.Errorf("%s：空形态不该有 import 块：\n%s", tc.name, src)
		}
	}

	// 落盘一次再解析一遍：写盘路径与渲染路径必须是同一份字节。
	module := t.TempDir()
	if err := os.MkdirAll(filepath.Join(module, ServerModsDir), 0o755); err != nil {
		t.Fatal(err)
	}
	if _, err := rewriteServerModsGen(module, []string{goldenOneModID, goldenTwoModIDA}); err != nil {
		t.Fatal(err)
	}
	onDisk, err := os.ReadFile(filepath.Join(module, ServerModsDir, serverModsGenFile))
	if err != nil {
		t.Fatal(err)
	}
	if err := loaderFormGuard(string(onDisk)); err != nil {
		t.Fatalf("落盘产物没过解析护栏：%v\n%s", err, onDisk)
	}
}

// TestGuardRejectsLegacyDuplicatePackage 是护栏的**反面证据**：把 v1.7.6 的真实坏形态喂进来，
// 护栏必须红。
//
// 为什么必须有这一条：只证明"好东西能过"说明不了护栏有效 —— 一个恒真的护栏（比如误写成
// `if false`）也能全绿。这里同时钉住坏形态的形态本身（package mods 出现 2 次），
// 否则"复刻得不像"会让这条用例退化成没有意义。
func TestGuardRejectsLegacyDuplicatePackage(t *testing.T) {
	bad := legacyV176Render([]string{goldenOneModID})
	if n := strings.Count(bad, "package mods"); n != 2 {
		t.Fatalf("复刻的旧产物里 package mods 出现 %d 次（期望 2）：说明这份复刻不像 v1.7.6 的现场，用例失去意义\n%s", n, bad)
	}
	err := loaderFormGuard(bad)
	if err == nil {
		t.Fatalf("护栏放过了 v1.7.6 的坏形态（护栏恒真 = 没有护栏）：\n%s", bad)
	}
	t.Logf("护栏按预期拦下旧坏形态：%v", err)

	// 旧形态确实在"旧产物 vs 新产物"上是可区分的：新产物过、旧产物不过。
	if err := loaderFormGuard(renderServerModsGen([]string{goldenOneModID})); err != nil {
		t.Fatalf("新产物没过护栏（那这条反面证据就没法比）：%v", err)
	}
	// 空形态两版都合法 —— 这正是 bug 能潜伏到"装了 mod 才炸"的原因，写下来免得后人误判。
	if err := loaderFormGuard(legacyV176Render(nil)); err != nil {
		t.Fatalf("旧版空形态本就合法（bug 只在非空形态），这里不该报错：%v", err)
	}
}

// TestServerModsGenEndToEndLoaderBuilds 是端到端证据：在临时模块里按**现场布局**落位一个
// 假 server 层 mod（mods/<id>/mod.json + mod.go），跑一次真正会写加载器的函数，然后对
// `./mods/` 真跑 `go build`，断言 exit 0。
//
// 顺带做反面：把 v1.7.6 的坏形态写进同一个模块，`go build ./mods/` 必须失败 ——
// 这既证明编译判据不恒真，也正是安装期新校验（verifyServerBuilds 增编 ./mods/）要拦的东西。
//
// 本机找不到 Go 工具链时（罕见，但别让用例变成环境依赖）退化为 go/parser + go/types：
// Importer=nil 允许"找不到包"，但不允许语法错 —— 口径见 loaderFormTypeCheck。
func TestServerModsGenEndToEndLoaderBuilds(t *testing.T) {
	module := t.TempDir()
	if err := os.MkdirAll(filepath.Join(module, ServerModsDir), 0o755); err != nil {
		t.Fatal(err)
	}
	writeTempModuleGoMod(t, module)
	writeFakeServerModPackage(t, module, goldenOneModID)

	changed, err := rewriteServerModsGen(module, []string{goldenOneModID})
	if err != nil || !changed {
		t.Fatalf("写加载器失败：changed=%v err=%v", changed, err)
	}
	genPath := filepath.Join(module, ServerModsDir, serverModsGenFile)
	src, err := os.ReadFile(genPath)
	if err != nil {
		t.Fatal(err)
	}
	if err := loaderFormGuard(string(src)); err != nil {
		t.Fatalf("端到端产物没过解析护栏：%v\n%s", err, src)
	}

	goExe, ok := goToolchain()
	if !ok {
		t.Log("本机找不到 Go 工具链（" + goToolchainHint() + "）：退化为 go/parser + go/types 判据")
		loaderFormTypeCheck(t, "好形态", string(src))
		return
	}
	target := "./" + ServerModsDir + "/"
	out, err := runGoBuild(goExe, module, "build", target)
	if err != nil {
		t.Fatalf("好形态应该编得过，实际 `go build %s` 失败：%v\n%s", target, err, out)
	}
	t.Logf("`go build %s` exit 0（无输出=通过）：%q", target, strings.TrimSpace(out))

	// 反面：同一个模块换成 v1.7.6 的坏形态，必须编不过。
	if err := os.WriteFile(genPath, []byte(legacyV176Render([]string{goldenOneModID})), 0o644); err != nil {
		t.Fatal(err)
	}
	out, err = runGoBuild(goExe, module, "build", target)
	if err == nil {
		t.Fatalf("坏形态（两处 package mods）竟然编得过 —— 编译判据恒真，安装期校验也就没意义了：%q", out)
	}
	if !strings.Contains(out, "syntax error") && !strings.Contains(out, "expected declaration") {
		t.Fatalf("坏形态确实编不过，但报错文案不是语法错（环境/缓存可疑，需人工看）：\n%s", out)
	}
	t.Logf("坏形态按预期编不过（第一行）：%s", strings.SplitN(strings.TrimSpace(out), "\n", 2)[0])
	// 退化为解析判据也要一致地红。
	if err := loaderFormGuard(legacyV176Render([]string{goldenOneModID})); err == nil {
		t.Fatal("坏形态没过编译却过了护栏：两条判据口径不一致")
	}
}

// TestVerifyServerBuildsCatchesBrokenLoader：安装期静态验证必须**覆盖生成的加载器**。
//
// 从前 verifyServerBuilds 只编 `./mods/<id>`：加载器自己语法坏掉（v1.7.6 的双包声明）时，
// 每个 mod 目录都编得过、安装照样报"成功"，直到下次起服务端才发现 —— 安装期 **0 阻断**。
//
// 这条用例把新判据钉住：
//   - 好形态：验证通过，且日志里出现"生成的 mod 加载器"这一步（证明 ./mods/ 真被编了）；
//   - 坏形态（v1.7.6 现场产物）：必须报错，且文案点出"生成的 mod 加载器编译失败"，
//     而不是把锅甩给 mod 自身的 `./mods/<id>`（那一步本来就是好的）。
func TestVerifyServerBuildsCatchesBrokenLoader(t *testing.T) {
	if _, ok := goToolchain(); !ok {
		t.Skipf("本机找不到 Go 工具链（%s）：安装期编译判据无法在本机验证", goToolchainHint())
	}
	module := t.TempDir()
	if err := os.MkdirAll(filepath.Join(module, ServerModsDir), 0o755); err != nil {
		t.Fatal(err)
	}
	writeTempModuleGoMod(t, module)
	writeFakeServerModPackage(t, module, goldenOneModID)
	ids := []string{goldenOneModID}

	if _, err := rewriteServerModsGen(module, ids); err != nil {
		t.Fatal(err)
	}
	res := &LayerResult{ModID: goldenOneModID}
	if err := verifyServerBuilds(module, ids, &LayerOptions{Root: module}, res); err != nil {
		t.Fatalf("好形态的安装期验证不该失败：%v\n%s", err, strings.Join(res.Lines, "\n"))
	}
	if joined := strings.Join(res.Lines, "\n"); !strings.Contains(joined, "生成的 mod 加载器") {
		t.Fatalf("验证日志里没有「生成的 mod 加载器」这一步（说明 ./mods/ 没被编）：\n%s", joined)
	}

	// 坏形态：把 v1.7.6 的现场产物写回加载器。
	genPath := filepath.Join(module, ServerModsDir, serverModsGenFile)
	if err := os.WriteFile(genPath, []byte(legacyV176Render(ids)), 0o644); err != nil {
		t.Fatal(err)
	}
	err := verifyServerBuilds(module, ids, &LayerOptions{Root: module}, &LayerResult{ModID: goldenOneModID})
	if err == nil {
		t.Fatal("加载器坏掉时安装期验证竟然通过 —— 这就是 v1.7.6 的安装期 0 阻断")
	}
	if !strings.Contains(err.Error(), "生成的 mod 加载器编译失败") {
		t.Fatalf("错误文案没点出是加载器的问题：%v", err)
	}
	if strings.Contains(err.Error(), "server 层静态验证编译失败（已回滚）：./"+ServerModsDir+"/"+goldenOneModID) {
		t.Fatalf("错误被误判成 mod 自身的编译失败（逐个 mod 那一步本应通过）：%v", err)
	}
}

// runGoBuild 在 moduleDir 里跑一次 go build（参数原样传给 go）。
//
// 环境刻意收紧到"离线 + 本地工具链"：临时模块没有依赖，GOPROXY=off 保证不会因为网络
// 或代理配置让用例变成环境依赖；GOTOOLCHAIN=local 防止 go.mod 里的版本声明触发下载。
func runGoBuild(goExe, moduleDir string, args ...string) (string, error) {
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Minute)
	defer cancel()
	cmd := goCommand(ctx, goExe, moduleDir, args...)
	cmd.Env = append(os.Environ(), "GOFLAGS=-mod=mod", "GOPROXY=off", "GO111MODULE=on", "GOTOOLCHAIN=local")
	out, err := cmd.CombinedOutput()
	return string(out), err
}

// writeTempModuleGoMod 写临时模块的 go.mod。
//
// 语言版本刻意写低（1.19）：这里只编 `func Register() {}` 这种最朴素的代码，
// 写低版本就不会因为本机 Go 比 go.mod 声明的新/旧而触发工具链切换（GOTOOLCHAIN=local 下会直接失败）。
func writeTempModuleGoMod(t *testing.T, module string) {
	t.Helper()
	if err := os.WriteFile(filepath.Join(module, "go.mod"),
		[]byte("module dfolan\n\ngo 1.19\n"), 0o644); err != nil {
		t.Fatal(err)
	}
}

// writeFakeServerModPackage 按现场布局落位一个假 server 层 mod：
// `mods/<id>/mod.json`（组织文件）+ `mods/<id>/mod.go`（package modpkg + Register()）。
//
// 权限串用 PermServerHook 常量（"server.hook"）：这里原本写死的是 "server.hooks"（多个 s），
// 因为另一个用例（TestRewriteServerModsGenIsDeterministicAndIdempotent）只调 rewriteServerModsGen、
// 从不读这份 mod.json，写错了也一直没人发现。夹具不该带着错字，改成常量。
func writeFakeServerModPackage(t *testing.T, module, id string) {
	t.Helper()
	dir := filepath.Join(module, ServerModsDir, id)
	if err := os.MkdirAll(dir, 0o755); err != nil {
		t.Fatal(err)
	}
	manifest := fmt.Sprintf(`{"schema":%d,"id":%q,"version":"1.0.0","name":"夹具 mod",`+
		`"permissions":[%q],"layers":{"server":{"package":".","hooks":[{"name":"server.boot"}]}}}`,
		Schema2, id, PermServerHook)
	if err := os.WriteFile(filepath.Join(dir, ManifestFile), []byte(manifest), 0o644); err != nil {
		t.Fatal(err)
	}
	modGo := "package " + ModPackageName + "\n\n" +
		"// Register 是夹具：真实 mod 在这里往服务端注册钩子。\n" +
		"func " + serverModRegisterFunc + "() {}\n"
	if err := os.WriteFile(filepath.Join(dir, "mod.go"), []byte(modGo), 0o644); err != nil {
		t.Fatal(err)
	}
	// 来源标记：与引擎落位后的现场一致（modkit 卸载/回滚靠它确认归属）。
	if err := os.WriteFile(filepath.Join(dir, serverModOwnerFile), []byte(id+"\n"), 0o644); err != nil {
		t.Fatal(err)
	}
}

// ---------------------------------------------------------------------------
// 多 server 层 mod 共存：端到端真编译（2026-10-07）
// ---------------------------------------------------------------------------

// multiModIDs 是端到端用例的 3 个 mod：两条压清洗规则（数字开头 / 连字符 / 点），
// 都是"真实 mod id 长得像的样子"，且 3 个一起装才够证明 ≥2 的情况真的闭环。
var multiModIDs = []string{goldenThreeModIDA, goldenThreeModIDB, goldenThreeModIDC}

// TestServerModsGenMultiModLoaderBuilds 是本任务的关键证据：**同时装多个 server 层 mod**
// 之后，生成的加载器必须真的能编过。
//
// 为什么不能只比 golden：golden 只证明"字节没漂移"，而 v1.7.6/v1.7.7 的默认-import 形态
// 字节同样稳定、却是**编不过**的（modpkg redeclared）。所以这里必须真跑编译器：
//
//	① 在**临时**启动器根 + **临时**客户端里，用**真实安装路径**（InstallLayers，与
//	   `modkit install` 同一函数）把 3 个最小 server 层 mod 逐个装上 —— 不碰业主现场；
//	② 断言生成的 mods/zz_mods_gen.go：`package mods` 恰好一次、go/parser 无错
//	   （loaderFormGuard）、每个 mod 一个**互不相同**的别名；
//	③ `go build ./mods/` 必须 exit 0（真编译器，不是 go/types 替代判据）；
//	④ 反向：把 v1.7.7 的**默认 import** 形态写回去，同一个模块必须 **exit 1**，
//	   且报错里出现 `redeclared`（证明 ①–③ 不是恒真）。
//
// 夹具按现场布局造：mod.json（schema2 + server.hooks + hooks:["Register"]）+ server/mod.go
// （package modpkg + func Register(){}）+ 宿主接线点（否则宿主门禁会先拦下）。
func TestServerModsGenMultiModLoaderBuilds(t *testing.T) {
	if _, ok := goToolchain(); !ok {
		t.Skipf("本机找不到 Go 工具链（%s）：这条用例的核心判据是真编译，跳过", goToolchainHint())
	}
	// 临时 root：**不是**业主的 C:\Game\dof\115us\115；临时 client 同理。
	root := t.TempDir()
	client := t.TempDir()
	module := filepath.Join(root, "server", "work", "dfo-lan")
	initServerModule(t, module) // go.mod + 宿主接线点

	for _, id := range multiModIDs {
		m := buildServerHookMod(t, id)
		// SkipVerifyBuild：这里的临时模块**没有真正的服务端源码**（只有 mods/ 下的夹具），
		// 安装期那次 ./mods/ 编译由本用例最后自己跑（判据更直接、输出可贴）。
		if _, err := InstallLayers(client, m, &LayerOptions{Root: root, SkipVerifyBuild: true}); err != nil {
			t.Fatalf("真实安装路径装 %s 失败：%v", id, err)
		}
		if !serverModInstalled(module, id) {
			t.Fatalf("装完之后 mods/%s/ 没落位", id)
		}
	}

	// 装完之后落盘的加载器必须列出**全部** mod（而不是最后一个）。
	genPath := filepath.Join(module, ServerModsDir, serverModsGenFile)
	raw, err := os.ReadFile(genPath)
	if err != nil {
		t.Fatalf("装完 3 个 mod 后读不到加载器：%v", err)
	}
	src := string(raw)
	// 真实落盘 == 渲染结果（安装路径与纯函数之间不该有第二个拼装点）。
	if want := renderServerModsGen(multiModIDs); src != want {
		t.Fatalf("落盘的加载器与渲染结果不一致：\n--- 落盘（%d 字节）---\n%s\n--- 渲染（%d 字节）---\n%s\n--- 首个差异 ---\n%s",
			len(src), src, len(want), want, firstDiff(src, want))
	}
	// ① 解析级护栏：package mods 恰好一次 + parser 无错（对新形态再跑一遍）。
	if err := loaderFormGuard(src); err != nil {
		t.Fatalf("多 mod 落盘产物没过解析护栏：%v\n%s", err, src)
	}
	if n := strings.Count(src, "package mods"); n != 1 {
		t.Fatalf("落盘产物里 package mods 出现 %d 次（必须 1 次）", n)
	}
	// ② 每个 mod 一条**显式别名** import，且别名互不相同。
	assertAliasedImports(t, src, multiModIDs)
	// 装完 3 个之后，加载器里的别名就是最终形态：与别名函数逐条对齐。
	aliasOf := serverModGoImportAlias(multiModIDs)
	for _, id := range sortedUnique(multiModIDs) {
		if !hasAliasedImportLine(src, aliasOf[id], ServerModImportPath(id)) {
			t.Fatalf("mod %s 的 import 没带别名（alias=%q）：\n%s", id, aliasOf[id], src)
		}
	}

	// ③ 真编译：多 mod 形态必须 exit 0。
	target := "./" + ServerModsDir + "/"
	out, err := runGoBuild(goToolchainMust(t), module, "build", target)
	if err != nil {
		t.Fatalf("多 mod 共存时 `go build %s` 竟然失败：%v\n加载器：\n%s\n编译器输出：\n%s", target, err, src, out)
	}
	t.Logf("多 mod 形态 `go build %s` exit 0（无输出=通过）：%q", target, strings.TrimSpace(out))

	// ④ 反向证据：同一个模块、同一批 mod，只把加载器换成 v1.7.7 的默认 import 形态 —— 必须 exit 1。
	old := oldV177DefaultImportLoader(multiModIDs)
	if err := os.WriteFile(genPath, []byte(old), 0o644); err != nil {
		t.Fatal(err)
	}
	if n := strings.Count(old, "import (\n"); n != 1 {
		t.Fatalf("v1.7.7 形态的复刻不对（import 块数量 %d）：\n%s", n, old)
	}
	out, err = runGoBuild(goToolchainMust(t), module, "build", target)
	if err == nil {
		t.Fatalf("v1.7.7 默认 import 形态（≥2 个 mod）竟然编得过 —— 编译判据恒真，本用例没有价值：%q", out)
	}
	if !strings.Contains(out, "redeclared") {
		t.Fatalf("旧形态确实 exit 1，但报错文案里没有 `redeclared`（判据口径可疑，需人工看）：\n%s", out)
	}
	t.Logf("v1.7.7 默认 import 形态按预期编不过，编译器输出原文：\n%s", strings.TrimSpace(out))

	// 反向的解析级一致性：旧形态本身就**不是**"干净产物"（它的 import 块里没有别名，
	// 且真编译器已经拒绝）—— 这里只断言"好形态过、坏形态不过"这条对比成立。
	if err := loaderFormGuard(src); err != nil {
		t.Fatalf("好形态在反向实验之后仍然应当过护栏：%v", err)
	}
}

// oldV177DefaultImportLoader 复刻 **v1.7.7 发布版**的加载器拼装：≥1 个 mod 时
// 一律用默认 import（不带别名），RegisterMods() 里重复写 `modpkg.Register()`。
//
// 它正是本次要修的现场形态：一个 mod 时完全正确，**两个及以上**时 Go 会报
// `modpkg redeclared in this block`（同一文件不能 import 两个同名包）。
// 保留这份复刻，是为了让"旧形态必红"成为可执行的反面证据，而不是一段口头结论。
func oldV177DefaultImportLoader(modIDs []string) string {
	ids := sortedUnique(modIDs)
	var b strings.Builder
	b.WriteString(serverModsGenHeader)
	b.WriteString(serverModsGenPackageDecl)
	b.WriteString("import (\n")
	for _, id := range ids {
		b.WriteString(fmt.Sprintf("\t%q\n", ServerModImportPath(id)))
	}
	b.WriteString(")\n\n")
	b.WriteString("// RegisterMods 按稳定顺序调用每个 mod 的注册入口。\n")
	b.WriteString("// 服务端在完成配置与存储初始化之后、开始监听之前调用它。\n")
	b.WriteString("func RegisterMods() {\n")
	for range ids {
		b.WriteString(fmt.Sprintf("\t%s.%s()\n", ModPackageName, serverModRegisterFunc))
	}
	b.WriteString("}\n")
	return b.String()
}

// goToolchainMust 是"已经确认有工具链"的场景里取 go 路径的小包装（拿不到直接 Fatal）。
func goToolchainMust(t *testing.T) string {
	t.Helper()
	exe, ok := goToolchain()
	if !ok {
		t.Fatalf("找不到 Go 工具链：%s", goToolchainHint())
	}
	return exe
}

// buildServerHookMod 造一个**最小但真**的 server 层 mod 包（zip）：
// 清单声明 server.hook 权限 + 一个合法的钩子点（server.boot），包内 server/mod.go 是
// `package modpkg` + `func Register(){}`（Register 是**编译期入口函数**，不是钩子点名）。
//
// 走 LoadPackage 而不是直接拼 Manifest2：这样安装路径上"包内布局校验、包名门禁
// （validateModPackageNames）、权限门、清单钩子点校验"全都真的过一遍，与 `modkit install` 完全同路。
func buildServerHookMod(t *testing.T, id string) *Manifest2 {
	t.Helper()
	m := map[string]any{
		"schema": Schema2, "id": id, "version": "1.0.0", "name": "多 mod 共存夹具",
		"permissions": []string{PermServerHook},
		"layers": map[string]any{"server": map[string]any{
			"package": ".", "hooks": []map[string]any{{"name": "server.boot", "note": "多 mod 共存夹具"}},
		}},
	}
	modGo := "package " + ModPackageName + "\n\n" +
		"// Register 是夹具：真实 mod 在这里往服务端注册钩子。\n" +
		"func " + serverModRegisterFunc + "() {}\n"
	zipPath := buildModZip(t, m, []pkgFile{{"server/mod.go", []byte(modGo)}})
	mm, err := LoadPackage(zipPath, false)
	if err != nil {
		t.Fatalf("夹具 mod %s 加载失败：%v", id, err)
	}
	return mm
}
