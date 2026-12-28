package embedded

import (
	"bytes"
	"crypto/sha256"
	"encoding/hex"
	"io/fs"
	"os"
	"path/filepath"
	"sort"
	"strings"
	"testing"
	"time"
)

// TestManifestMatchesEmbedded 逐文件核对内嵌内容与发布清单。
//
// 业主的验收口径是「嵌入内容必须与 C:\Game\dof\115us\115\server\work\dfo-lan\{configs,
// cmd\wireprobe\testdata} 逐字节一致」。跨仓库路径不能进单测（另一台机器上没有 115 仓库），
// 所以真正钉住的是**复制那一刻**的 sha256 清单：复制脚本/流程一旦出错、或将来有人只改一边，
// 这条用例立刻红。
func TestManifestMatchesEmbedded(t *testing.T) {
	onDisk := map[string]string{}
	err := fs.WalkDir(FS(), ".", func(rel string, d fs.DirEntry, err error) error {
		if err != nil {
			return err
		}
		if d.IsDir() {
			return nil
		}
		data, err := fs.ReadFile(FS(), rel)
		if err != nil {
			return err
		}
		sum := sha256.Sum256(data)
		onDisk[rel] = hex.EncodeToString(sum[:])
		return nil
	})
	if err != nil {
		t.Fatalf("遍历内嵌文件树失败：%v", err)
	}

	for rel, want := range manifest {
		got, ok := onDisk[rel]
		if !ok {
			t.Errorf("清单里有 %s，但内嵌树里没有它", rel)
			continue
		}
		if got != want {
			t.Errorf("%s 内容已变：清单 %s，内嵌实际 %s", rel, want, got)
		}
	}
	for rel := range onDisk {
		if _, ok := manifest[rel]; !ok {
			t.Errorf("内嵌树里有 %s，但清单没登记（改了内容就要同步清单）", rel)
		}
	}
}

// TestEmbeddedCoversGatewayNeeds 钉住「网关/编排真正要读的那几个非 configs 文件必须在包里」。
//
// 2026-10-05 现场（业主真机 1.6.6）：从零拉取只拿到 server-bin + server-configs，
// 网关命令行里的 -select-probe-config / -town-entry-probe 指向
// cmd/wireprobe/testdata/*.json —— 两个包都没有这个目录，网关起来就走
// 「PVF candidate catalogs: …」那条失败路径。这几行就是那次事故的回归防线。
func TestEmbeddedCoversGatewayNeeds(t *testing.T) {
	required := []string{
		// 编排命令行（internal/launcher/gateway.go）点名、且必须真实存在的文件。
		"work/dfo-lan/cmd/wireprobe/testdata/select-parser-probe.json",
		"work/dfo-lan/cmd/wireprobe/testdata/select-world-probe.json",
		"work/dfo-lan/cmd/wireprobe/testdata/town-entry-probe.json",
		// 默认 profile 的必读项与清单里的 check。
		"work/dfo-lan/configs/pvf-default.json",
		"work/dfo-lan/configs/pvf-enhancement-policy.json",
		"work/dfo-lan/configs/pvf-vault-policy.json",
		"work/dfo-lan/configs/pvf-drop-policy.json",
		"work/dfo-lan/configs/pvf-scene-policy.json",
		"work/dfo-lan/configs/pvf-mine-policy.json",
		"work/dfo-lan/configs/pvf-script-warp-policy.json",
		"work/dfo-lan/configs/pvf-layer-revisit-policy.json",
		"work/dfo-lan/configs/pvf-character-policy.json",
		"work/dfo-lan/configs/pvf-box-policy.json",
		"work/dfo-lan/configs/pvf-item-shop-policy.json",
		"work/dfo-lan/configs/character-rules.odyssey-release.json",
		"work/dfo-lan/configs/characters.skycastle-release.json",
		// next37 档（业主现场那一档）命令行引用的三份。
		"work/dfo-lan/configs/channel.local35.json",
		"work/dfo-lan/configs/inventory.current37.json",
		"work/dfo-lan/configs/itemshop-candidate.json",
		"work/dfo-lan/configs/apocalypse.generated.json",
		"work/dfo-lan/configs/randomoption.current37.json",
	}
	for _, rel := range required {
		if !Has(rel) {
			t.Errorf("内嵌内容缺少网关必需文件：%s", rel)
		}
	}
}

// runtimeOnlyTestdata 是**服务端非测试代码**点名的 cmd/wireprobe/testdata 文件。
// 逐条给出来路（实测 2026-10-07，服务端 8e6c6bab 谱系），因为这条用例判的是"不许多"：
// 往里加一项，就得在这里同时说清服务端哪一行运行期代码读它。
//
//	internal/launcher/gateway.go:161/169/178  组网关命令行时按绝对路径点名三份探针 JSON
//	internal/launcher/fixture.go:206          LoginResponseBin 优先 login-normal22.bin
//	                                        （缺失才退回 runtime/login_ok.bin）
var runtimeOnlyTestdata = map[string]string{
	"work/dfo-lan/cmd/wireprobe/testdata/login-normal22.bin":       "fixture.go LoginResponseBin",
	"work/dfo-lan/cmd/wireprobe/testdata/select-parser-probe.json": "gateway.go -select-probe-config",
	"work/dfo-lan/cmd/wireprobe/testdata/select-world-probe.json":  "gateway.go select-world 探针",
	"work/dfo-lan/cmd/wireprobe/testdata/town-entry-probe.json":    "gateway.go -town-entry-probe",
}

// TestEmbeddedTestdataSetIsRuntimeOnly 钉住内嵌的 testdata **只允许**上面那四份运行期必读件。
//
// 与 TestEmbeddedCoversGatewayNeeds 是一对相反的方向：那条管"必需的不能少"（网关一起来就退出），
// 这条管"多余的不能多"。为什么"多余"值得单独守：释放规则是"盘上已存在的一律不动"（保护玩家
// 改过的配置），所以每多嵌一份只有服务端 `go test` 用得着的捕获件，就多一条**每次启动都会响、
// 且永远追不平**的告警 —— 那些捕获件跟着服务端参数集重生成，内置那份必然越落越远。
//
// 现场（业主 2026-10-07 10:56 的启动日志）：两行「已存在且与内置版本不同」全部落在
// cmd/wireprobe/testdata/{config_help,config_legacy}.json，而把内嵌树 81 份逐个与包根盘上那份
// 比，只有这两份不同；再全仓找读者（含服务端仓的非测试代码），这两份只出现在
// cmd/wireprobe/config_test.go 里 —— 网关与编排 CLI 一个字都不读。同批撤掉的还有
// evil_justice_layer.json（143 KB，只有测试读）、monster_death_after_advancement_20260922.json
// （只有测试读）与 odyssey-equipment.data / .index.json（全仓零引用）。
//
// 判据取集合相等而不是"包含"：只写"不许有那几份"的话，下一次有人整份复制 testdata 目录时
// 会挑一个没被点名的新文件混进来，那条路径上没有任何东西会响。
func TestEmbeddedTestdataSetIsRuntimeOnly(t *testing.T) {
	const dir = "work/dfo-lan/cmd/wireprobe/testdata"
	var got []string
	err := fs.WalkDir(FS(), dir, func(rel string, d fs.DirEntry, err error) error {
		if err != nil {
			return err
		}
		if !d.IsDir() {
			got = append(got, rel)
		}
		return nil
	})
	if err != nil {
		t.Fatalf("遍历 %s 失败：%v", dir, err)
	}
	if len(got) == 0 {
		t.Fatalf("%s 里一份都没有：网关会一起来就退出（见 TestEmbeddedCoversGatewayNeeds）", dir)
	}
	for _, rel := range got {
		if _, ok := runtimeOnlyTestdata[rel]; !ok {
			t.Errorf("内嵌了运行期没人读的 testdata：%s —— 服务端参数集一动，这条「已存在且与内置版本不同」就永久挂在每次启动的日志里。"+
				"确实需要：去 runtimeOnlyTestdata 里写明是哪一行非测试代码读它；只是测试用的捕获件：从 files/ 与 manifest.go 里撤掉", rel)
		}
	}
	have := map[string]bool{}
	for _, rel := range got {
		have[rel] = true
	}
	for rel, why := range runtimeOnlyTestdata {
		if !have[rel] {
			t.Errorf("缺少运行期必读的 %s（%s）", rel, why)
		}
	}
}

// TestRelFromPackPath 钉住"包根相对路径 → 内嵌路径"的换算（落点算错会让释放写到别处）。
func TestRelFromPackPath(t *testing.T) {
	cases := map[string]string{
		"server/work/dfo-lan/configs/pvf-default.json":                 "work/dfo-lan/configs/pvf-default.json",
		"server/work/dfo-lan/cmd/wireprobe/testdata/town-entry-probe.json": "work/dfo-lan/cmd/wireprobe/testdata/town-entry-probe.json",
	}
	for packRel, want := range cases {
		if got := RelFromPackPath(packRel); got != want {
			t.Errorf("RelFromPackPath(%q) = %q，want %q", packRel, got, want)
		}
	}
	if got := PackPath(`C:\root`, "work/dfo-lan/configs/pvf-default.json"); got != filepath.Join(`C:\root`, "server", "work", "dfo-lan", "configs", "pvf-default.json") {
		t.Errorf("PackPath 落点不对：%q", got)
	}
}

// TestReleaseWritesMissingFiles 首次释放：盘上什么都没有时把内嵌内容全部写下来。
func TestReleaseWritesMissingFiles(t *testing.T) {
	root := t.TempDir()
	res, err := Release(root)
	if err != nil {
		t.Fatalf("释放失败：%v", err)
	}
	if len(res.Failed) != 0 {
		t.Fatalf("不该有失败项：%+v", res.Failed)
	}
	if len(res.Created) != Count() {
		t.Fatalf("首次释放应写全 %d 个文件，实际 %d 个", Count(), len(res.Created))
	}
	for rel, want := range manifest {
		target := filepath.Join(root, filepath.FromSlash(rel))
		got, err := fileSHA256(target)
		if err != nil {
			t.Fatalf("%s 没落地：%v", rel, err)
		}
		if got != want {
			t.Errorf("%s 落地内容与内置不符：%s", rel, got)
		}
	}
}

// TestReleaseIsIdempotentAndNeverRewrites 第二次释放必须零写入：mtime 一个都不许变。
//
// 为什么较真 mtime：释放发生在每次启动的准备环境里，覆盖写会让服务端正在读的
// configs 出现「内容没变但 mtime 变了」的假更新，也让玩家每次开启动器都白写 14 MB。
func TestReleaseIsIdempotentAndNeverRewrites(t *testing.T) {
	root := t.TempDir()
	if _, err := Release(root); err != nil {
		t.Fatalf("首次释放失败：%v", err)
	}
	probe := "work/dfo-lan/configs/pvf-default.json"
	before, err := os.Stat(filepath.Join(root, filepath.FromSlash(probe)))
	if err != nil {
		t.Fatal(err)
	}

	// 睡一觉让「有没有重写」在 mtime 上可判（同秒内的时间戳分辨率不足以区分）。
	time.Sleep(20 * time.Millisecond)

	res, err := Release(root)
	if err != nil {
		t.Fatalf("第二次释放失败：%v", err)
	}
	if len(res.Created) != 0 {
		t.Errorf("第二次释放不该再写任何文件，实际写了 %d 个：%v", len(res.Created), res.Created)
	}
	if len(res.SkippedExisting) != 0 {
		t.Errorf("内容一致时不该记为「不同」：%v", res.SkippedExisting)
	}
	if len(res.Identical) != Count() {
		t.Errorf("应全部命中「已存在且一致」%d 个，实际 %d 个", Count(), len(res.Identical))
	}
	after, err := os.Stat(filepath.Join(root, filepath.FromSlash(probe)))
	if err != nil {
		t.Fatal(err)
	}
	if !before.ModTime().Equal(after.ModTime()) {
		t.Errorf("内容一致时不该重写：mtime %v → %v", before.ModTime(), after.ModTime())
	}
}

// TestReleaseKeepsDifferingExistingFile 反向用例（业主明确要求的验收项）：
// 玩家/我们改过的 configs 绝不覆盖 —— 内容与 mtime 都不变，并被记进 SkippedExisting。
func TestReleaseKeepsDifferingExistingFile(t *testing.T) {
	root := t.TempDir()
	if _, err := Release(root); err != nil {
		t.Fatalf("首次释放失败：%v", err)
	}
	rel := "work/dfo-lan/configs/pvf-default.json"
	target := filepath.Join(root, filepath.FromSlash(rel))

	custom := []byte("{\"binary\":\"bin/wireprobe-pvf.exe\",\"environment\":{}}\n")
	if err := os.WriteFile(target, custom, 0o644); err != nil {
		t.Fatal(err)
	}
	// 把 mtime 钉到一个明显不同的时刻：如果实现偷偷重写了，这条会抓到。
	past := time.Date(2020, 1, 2, 3, 4, 5, 0, time.UTC)
	if err := os.Chtimes(target, past, past); err != nil {
		t.Fatal(err)
	}
	before, err := os.Stat(target)
	if err != nil {
		t.Fatal(err)
	}

	res, err := Release(root)
	if err != nil {
		t.Fatalf("释放失败：%v", err)
	}
	if len(res.Created) != 0 {
		t.Errorf("有差异的文件不该被写：%v", res.Created)
	}
	found := false
	for _, skipped := range res.SkippedExisting {
		if skipped == rel {
			found = true
		}
	}
	if !found {
		t.Errorf("%s 内容不同，应记进 SkippedExisting，实际 %v", rel, res.SkippedExisting)
	}

	after, err := os.Stat(target)
	if err != nil {
		t.Fatal(err)
	}
	if !before.ModTime().Equal(after.ModTime()) {
		t.Errorf("绝不覆盖：mtime 被改了 %v → %v", before.ModTime(), after.ModTime())
	}
	data, err := os.ReadFile(target)
	if err != nil {
		t.Fatal(err)
	}
	if string(data) != string(custom) {
		t.Errorf("绝不覆盖：内容被改了 → %s", data)
	}
}

// TestReleaseWritesAtomicallyLeavingNoTempFiles 原子写：临时文件不能留在包根里。
func TestReleaseWritesAtomicallyLeavingNoTempFiles(t *testing.T) {
	root := t.TempDir()
	if _, err := Release(root); err != nil {
		t.Fatalf("释放失败：%v", err)
	}
	var leftovers []string
	err := filepath.WalkDir(root, func(p string, d fs.DirEntry, err error) error {
		if err != nil {
			return err
		}
		if d.IsDir() {
			return nil
		}
		if filepath.Ext(p) == ".tmp" {
			leftovers = append(leftovers, p)
		}
		return nil
	})
	if err != nil {
		t.Fatal(err)
	}
	if len(leftovers) > 0 {
		sort.Strings(leftovers)
		t.Errorf("包根里留了临时文件：%v", leftovers)
	}
}

// TestReleaseIgnoresLineEndingOnlyDifference 行尾不算差异。
//
// 现场（业主 2026-10-06 给的玩家日志 C:\Users\Ricar\Desktop\logs\launcher-20261006.log）：
// 玩家每次启动都看到三行 `已存在且与内置版本不同，保持现有文件：…`，
// 而盘上那份与内嵌那份**一个字都不差**，只是行尾不同（exe 里是 LF，盘上那份来自
// 整合包解压 / git 检出 = CRLF，或反过来）。判据只按字节比，就会把同一份配置报成"不同"。
//
// 这里钉两件事：① 只差行尾 → 记 Identical、零写入、不报警；② 内容真的不同 → 仍然报警
//（保护玩家改过的配置那条绝不能因为这次放宽而失效，见上一条用例）。
func TestReleaseIgnoresLineEndingOnlyDifference(t *testing.T) {
	root := t.TempDir()
	// 与调用方同一套落点（cli.go）：释放写 <root>/server/**，Drift 也按包根看。
	if _, err := Release(filepath.Join(root, RelUnderPackRoot)); err != nil {
		t.Fatalf("释放失败：%v", err)
	}
	rel := "work/dfo-lan/configs/pvf-default.json"
	target := filepath.Join(root, RelUnderPackRoot, filepath.FromSlash(rel))
	embeddedData, err := fs.ReadFile(FS(), rel)
	if err != nil {
		t.Fatal(err)
	}
	// 把盘上那份改成 CRLF（等价于"整包解压出来的那份"）。
	crlf := bytes.ReplaceAll(embeddedData, []byte("\n"), []byte("\r\n"))
	if bytes.Equal(crlf, embeddedData) {
		t.Fatalf("%s 里没有换行，这条用例失去意义", rel)
	}
	if err := os.WriteFile(target, crlf, 0o644); err != nil {
		t.Fatal(err)
	}
	past := time.Date(2020, 1, 2, 3, 4, 5, 0, time.UTC)
	if err := os.Chtimes(target, past, past); err != nil {
		t.Fatal(err)
	}

	res, err := Release(filepath.Join(root, RelUnderPackRoot))
	if err != nil {
		t.Fatalf("释放失败：%v", err)
	}
	for _, skipped := range res.SkippedExisting {
		if skipped == rel {
			t.Fatalf("只差行尾不该报「与内置版本不同」：%v", res.SkippedExisting)
		}
	}
	found := false
	for _, same := range res.Identical {
		if same == rel {
			found = true
		}
	}
	if !found {
		t.Fatalf("只差行尾应当记进 Identical，实际 Identical=%d 项", len(res.Identical))
	}
	if len(res.Created) != 0 {
		t.Errorf("只差行尾不该重写任何文件：%v", res.Created)
	}
	st, err := os.Stat(target)
	if err != nil {
		t.Fatal(err)
	}
	if !st.ModTime().Equal(past) {
		t.Errorf("只差行尾时也不许重写（mtime 被改）：%v", st.ModTime())
	}
	// 自检那一项同样不该误报。
	for _, drift := range Drift(root) {
		if drift == RelUnderPackRoot+"/"+rel {
			t.Fatalf("只差行尾不该记进 Drift：%v", Drift(root))
		}
	}
}

// TestDriftFlagsRealContentDifference 反向：内容真的不同时，自检仍然报出来。
func TestDriftFlagsRealContentDifference(t *testing.T) {
	root := t.TempDir()
	if _, err := Release(filepath.Join(root, RelUnderPackRoot)); err != nil {
		t.Fatalf("释放失败：%v", err)
	}
	rel := "work/dfo-lan/configs/pvf-default.json"
	target := filepath.Join(root, RelUnderPackRoot, filepath.FromSlash(rel))
	if err := os.WriteFile(target, []byte("{\"binary\":\"bin/wireprobe-pvf.exe\"}\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	for _, drift := range Drift(root) {
		if drift == RelUnderPackRoot+"/"+rel {
			return
		}
	}
	t.Fatalf("内容不同必须报进 Drift：%v", Drift(root))
}

// TestReleaseEmptyRootIsNoop 没有包根时（root == ""）不做任何事，也不报错。
func TestReleaseEmptyRootIsNoop(t *testing.T) {
	res, err := Release("")
	if err != nil {
		t.Fatalf("空包根不该报错：%v", err)
	}
	if res.Total() != 0 {
		t.Errorf("空包根应零动作，实际 %d 项", res.Total())
	}
}

// TestSourceBaselineIsRecorded 钉住"这份快照抄自服务端哪一笔提交"必须有记录。
//
// 释放规则是"盘上已存在的一律不动"（保护玩家改过的配置），所以内嵌快照只会随服务端更新
// 越落越远。日志那句"已存在且与内置版本不同"有两种**相反**的原因 —— 玩家改过（该保住）
// 或快照过期（该刷新）—— 分得开全靠这个来源提交。
// 现场 2026-10-06：boostup662（MR 159）之后盘上 configs/pvf-default.json 的
// DFO_PVF_CATALOGS 比内置多一个 boostup 域，新装机器会**静默少一个内容域**，
// 而当时日志里没有任何一条信息能指向"该刷新的是内置快照"。
func TestSourceBaselineIsRecorded(t *testing.T) {
	if len(SourceBaseline) < 7 || len(SourceBaseline) > 40 {
		t.Fatalf("SourceBaseline 应是服务端仓库的提交短 SHA，实际 %q", SourceBaseline)
	}
	for _, r := range SourceBaseline {
		if !((r >= '0' && r <= '9') || (r >= 'a' && r <= 'f')) {
			t.Fatalf("SourceBaseline 只该是十六进制字符，实际 %q", SourceBaseline)
		}
	}
	// 提示语必须把来源讲出来：只说"不同"不足以判方向。
	if !strings.Contains(SkippedExistingNote(), SourceBaseline) {
		t.Errorf("保持原样那句提示里要带上来源提交，实际：%s", SkippedExistingNote())
	}
}
