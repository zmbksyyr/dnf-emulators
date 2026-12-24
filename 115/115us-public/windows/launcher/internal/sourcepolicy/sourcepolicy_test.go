package sourcepolicy

// sourcepolicy_test.go —— 业主 2026-10-07「修复更新源」这条需求的**机械护栏**。
//
// 四条护栏（每条都对应需求里的一句话，不是为了凑覆盖率）：
//
//	① 默认服务端源 == https://gitgud.io/fuckworld/115、默认启动器源 ==
//	   https://gitgud.io/yh9/115us-dfolauncher；
//	② 默认表里**不存在**任何其它 endpoint：把 internal/config 里所有 `default*` 声明的
//	   http(s) 字面量列出来，断言集合**恰好等于**那两项；
//	③ 全仓（非测试代码）不存在回退调用：用 go/parser 解析语法树，断言
//	   UpdateFallback / SelfUpdateFallback / CheckWithFallback / ApplyWithFallback
//	   作为**被调用/被选择**的标识符出现次数为 0（注释里提到它们不算）；
//	④ 源切换动作被拒绝：**真的调用** update.setSource / selfupdate.setSource 两个入口，
//	   断言返回明确错误（含固定源与设置文件路径），而不是静默成功。

import (
	"encoding/json"
	"go/ast"
	"go/parser"
	"go/token"
	"io/fs"
	"path/filepath"
	"sort"
	"strconv"
	"strings"
	"testing"

	"dfolauncher/internal/appui"
	"dfolauncher/internal/config"
)

// repoRel 返回仓库根（本包位于 internal/sourcepolicy，所以往上两级）。
func repoRel(parts ...string) string {
	return filepath.Join(append([]string{"..", ".."}, parts...)...)
}

// ---------- ① 默认源 ----------

func TestDefaultSourcesArePinned(t *testing.T) {
	root := t.TempDir()
	// 没有设置文件时必须就是业主点名的那两项。
	gotServer, gotServerBranch, enabled := config.UpdateSource(root)
	if gotServer != "https://gitgud.io/fuckworld/115" || gotServerBranch != "main" || !enabled {
		t.Fatalf("默认服务端源应为 https://gitgud.io/fuckworld/115 @ main（enabled），实际 %q @ %q（enabled=%v）",
			gotServer, gotServerBranch, enabled)
	}
	gotLauncher, gotLauncherBranch := config.SelfUpdateSource(root)
	if gotLauncher != "https://gitgud.io/yh9/115us-dfolauncher" || gotLauncherBranch != "master" {
		t.Fatalf("默认启动器源应为 https://gitgud.io/yh9/115us-dfolauncher @ master，实际 %q @ %q",
			gotLauncher, gotLauncherBranch)
	}
	// 发布仓库侧（预编译包/清单）读的也是同一个服务端主源。
	if ep, br := config.ReleaseSource(root); ep != gotServer || br != gotServerBranch {
		t.Fatalf("发布仓库侧的缺省源应与服务端主源一致，实际 %q @ %q", ep, br)
	}
}

// ---------- ② 默认表恰好只有这两项 ----------

// httpLiteralsInDefaultDecls 用 go/parser 把 internal/config 里所有**缺省值声明**（名字以
// default 开头的常量/变量）的 http(s) 字面量收出来。
//
// 为什么不用正则扫源码：缺省值是分散的（const 块 + retired* 变量），正则很容易漏掉一行或把
// 注释里的示例地址算进来。语法树只认真正的声明。
func httpLiteralsInDefaultDecls(t *testing.T, path string) []string {
	t.Helper()
	fset := token.NewFileSet()
	f, err := parser.ParseFile(fset, path, nil, 0)
	if err != nil {
		t.Fatalf("解析 %s 失败：%v", path, err)
	}
	var out []string
	for _, d := range f.Decls {
		gen, ok := d.(*ast.GenDecl)
		if !ok || (gen.Tok != token.CONST && gen.Tok != token.VAR) {
			continue
		}
		for _, spec := range gen.Specs {
			vs, ok := spec.(*ast.ValueSpec)
			if !ok {
				continue
			}
			for i, name := range vs.Names {
				if !strings.HasPrefix(name.Name, "default") {
					continue
				}
				values := vs.Values
				if i < len(vs.Values) {
					values = []ast.Expr{vs.Values[i]}
				}
				for _, v := range values {
					lit, ok := v.(*ast.BasicLit)
					if !ok || lit.Kind != token.STRING {
						continue
					}
					s, err := strconv.Unquote(lit.Value)
					if err != nil {
						continue
					}
					if strings.HasPrefix(s, "http://") || strings.HasPrefix(s, "https://") {
						out = append(out, s)
					}
				}
			}
		}
	}
	return out
}

func TestDefaultTableHasExactlyTwoEndpoints(t *testing.T) {
	path := repoRel("internal", "config", "settings.go")
	got := httpLiteralsInDefaultDecls(t, path)
	sort.Strings(got)
	want := []string{
		"https://gitgud.io/fuckworld/115",
		"https://gitgud.io/yh9/115us-dfolauncher",
	}
	sort.Strings(want)
	if len(got) != len(want) || got[0] != want[0] || got[1] != want[1] {
		t.Fatalf("默认表里的 endpoint 应当恰好是 %v，实际 %v", want, got)
	}
	// 明确断言第三方镜像/备用源一个都不在缺省值里。
	for _, banned := range []string{"RicardoLz", "github.com", "KinkOwO", "suiyuxuan64-ship-it", "gitee"} {
		for _, ep := range got {
			if strings.Contains(ep, banned) {
				t.Fatalf("缺省值里不该再有已删除的源 %q：%q", banned, ep)
			}
		}
	}
}

// ---------- ③ 非测试代码里没有任何回退调用 ----------

// bannedFallbackCalls 是被业主点名删除的那条链上的函数名。
//
// 定义可以留（要求允许"留定义禁调用"），但**调用点必须是 0** —— 所以这里只抓"被调用/被选择"
// 的形态，注释与文档里提到这些名字不算违规。
var bannedFallbackCalls = []string{
	"UpdateFallback",
	"SelfUpdateFallback",
	"CheckWithFallback",
	"ApplyWithFallback",
}

func TestNoFallbackCallSitesInProductionCode(t *testing.T) {
	root := repoRel()
	fset := token.NewFileSet()
	var offences []string
	var scanned int

	err := filepath.WalkDir(root, func(path string, d fs.DirEntry, err error) error {
		if err != nil {
			return err
		}
		if d.IsDir() {
			switch d.Name() {
			case ".git", "node_modules", "bin", "tools", "native":
				return filepath.SkipDir
			}
			return nil
		}
		if !strings.HasSuffix(path, ".go") || strings.HasSuffix(path, "_test.go") {
			return nil // 只看非测试代码
		}
		f, perr := parser.ParseFile(fset, path, nil, 0)
		if perr != nil {
			return nil // 解析不了的文件不因它阻断护栏（构建标签下的片段不应影响主链）
		}
		scanned++
		rel, _ := filepath.Rel(root, path)
		ast.Inspect(f, func(n ast.Node) bool {
			switch v := n.(type) {
			case *ast.CallExpr:
				if id, ok := v.Fun.(*ast.Ident); ok {
					for _, banned := range bannedFallbackCalls {
						if id.Name == banned {
							offences = append(offences, rel+":"+strconv.Itoa(fset.Position(v.Pos()).Line)+" 调用 "+banned)
						}
					}
				}
			case *ast.SelectorExpr:
				for _, banned := range bannedFallbackCalls {
					if v.Sel != nil && v.Sel.Name == banned {
						offences = append(offences, rel+":"+strconv.Itoa(fset.Position(v.Pos()).Line)+" 选择 "+banned)
					}
				}
			}
			return true
		})
		return nil
	})
	if err != nil {
		t.Fatalf("遍历仓库失败：%v", err)
	}
	if scanned < 100 {
		t.Fatalf("只扫到 %d 个非测试 Go 文件，路径大概是错的（护栏会假绿）", scanned)
	}
	if len(offences) != 0 {
		t.Fatalf("非测试代码里不该有任何回退调用（业主 2026-10-07：不再支持源自动回退），实际：\n%s",
			strings.Join(offences, "\n"))
	}
	t.Logf("已扫描 %d 个非测试 Go 文件：回退调用 0 处", scanned)
}

// ---------- ④ 源切换动作被拒绝 ----------

// recordingRegistrar 接住注册的动作，供测试直接调用（appui.App 的 handler() 未导出）。
type recordingRegistrar struct {
	handlers map[string]appui.Handler
}

func newRecordingRegistrar() *recordingRegistrar {
	return &recordingRegistrar{handlers: map[string]appui.Handler{}}
}

func (r *recordingRegistrar) Handle(method string, h appui.Handler) { r.handlers[method] = h }

func TestSourceSwitchActionsAreRejected(t *testing.T) {
	root := t.TempDir()
	reg := newRecordingRegistrar()
	RegisterGuards(reg, func() string { return root })

	methods := Methods()
	if len(methods) != 2 {
		t.Fatalf("被禁用的源切换动作应当恰好两个，实际 %v", methods)
	}
	for _, m := range methods {
		h, ok := reg.handlers[m]
		if !ok {
			t.Fatalf("动作 %q 没有注册", m)
		}
		// 传一份**看起来完全合法**的切换请求：必须失败，而不是静默成功。
		payload, _ := json.Marshal(map[string]string{
			"endpoint": "https://example.com/some/repo",
			"branch":   "master",
		})
		got, err := h(payload)
		if err == nil {
			t.Fatalf("%q 必须返回明确错误（不是静默成功），实际返回 %v", m, got)
		}
		if got != nil {
			t.Fatalf("%q 报错时不该同时返回结果：%v", m, got)
		}
		msg := err.Error()
		// 报错必须说清：不再支持源切换、自定义该去改哪个文件、不会自动回退。
		for _, want := range []string{"不再支持源切换", "launcher.settings.json", "不会自动回退"} {
			if !strings.Contains(msg, want) {
				t.Fatalf("%q 的报错里应当有 %q，实际：\n%s", m, want, msg)
			}
		}
		switch m {
		case SourceSwitchUpdate:
			for _, want := range []string{"https://gitgud.io/fuckworld/115", "update.endpoint"} {
				if !strings.Contains(msg, want) {
					t.Fatalf("服务端源切换的报错里应当有 %q，实际：\n%s", want, msg)
				}
			}
		case SourceSwitchSelfUpdate:
			for _, want := range []string{"https://gitgud.io/yh9/115us-dfolauncher", "selfupdate.endpoint"} {
				if !strings.Contains(msg, want) {
					t.Fatalf("启动器源切换的报错里应当有 %q，实际：\n%s", want, msg)
				}
			}
		}
		t.Logf("%s 的报错（原样）：%s", m, msg)
	}

	// 参数格式坏掉时如实报参数错误（不能都推给"功能已禁用"）。
	if _, err := reg.handlers[SourceSwitchUpdate](json.RawMessage("{不是 JSON")); err == nil {
		t.Fatal("坏参数应当报 JSON 错误")
	}
	// 未知动作也要有明确说法，不能返回 nil。
	if err := DisabledError("update.whatever", root); err == nil {
		t.Fatal("未知动作应当报错")
	}
}
