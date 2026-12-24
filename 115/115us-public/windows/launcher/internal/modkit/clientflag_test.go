package modkit

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// 客户端旗子是"启动器代玩家改写 mod 的配置"，改坏了就是别人文件的损坏，
// 所以这里钉的全是字节级事实：只准动那一个值，其余一个字节都不许变。

const rulesJSON = "{\n" +
	"  \"schema\": 1,\n" +
	"  \"enabled\": false,\n" +
	"  \"rules\": [\n" +
	"    { \"id\": \"zeta\", \"enabled\": true, \"percent\": 1000 },\n" +
	"    { \"id\": \"alpha\", \"enabled\": false, \"percent\": 200 }\n" +
	"  ]\n" +
	"}\n"

func writeFlagFile(t *testing.T, dir, name, body string) string {
	t.Helper()
	full := filepath.Join(dir, name)
	if err := os.MkdirAll(filepath.Dir(full), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(full, []byte(body), 0o644); err != nil {
		t.Fatal(err)
	}
	return full
}

func TestSetJSONTopBoolTouchesOnlyThatValue(t *testing.T) {
	next, err := setJSONTopBool([]byte(rulesJSON), "enabled", true)
	if err != nil {
		t.Fatal(err)
	}
	got := string(next)
	if !strings.Contains(got, `"enabled": true`) {
		t.Fatalf("顶层 enabled 没改成 true：%s", got)
	}
	// 玩家自己的规则必须逐字保留：顺序不重排、嵌套的 enabled 不动。
	if !strings.Contains(got, `{ "id": "zeta", "enabled": true, "percent": 1000 },`) {
		t.Errorf("rules 里 zeta 那条被动过了：%s", got)
	}
	if !strings.Contains(got, `{ "id": "alpha", "enabled": false, "percent": 200 }`) {
		t.Errorf("rules 里 alpha 那条被动过了：%s", got)
	}
	if !strings.HasPrefix(got, "{\n  \"schema\": 1,\n") {
		t.Errorf("键序/缩进被重排了：%q", got[:24])
	}
	// 除了那一处 5→4 字节的差额，行数必须一致。
	if n := strings.Count(got, "\n"); n != strings.Count(rulesJSON, "\n") {
		t.Errorf("行数变了：%d vs %d", n, strings.Count(rulesJSON, "\n"))
	}
}

func TestSetJSONTopBoolFlipsEveryDuplicateKey(t *testing.T) {
	body := "{ \"enabled\": false, \"x\": 1, \"enabled\": false }\n"
	next, err := setJSONTopBool([]byte(body), "enabled", true)
	if err != nil {
		t.Fatal(err)
	}
	if n := strings.Count(string(next), "true"); n != 2 {
		t.Errorf("重复顶层键只翻了一处（留一半改一半就是看运气的控件）：%s", next)
	}
}

func TestJSONFlagRefusesWhatItCannotSafelyRewrite(t *testing.T) {
	cases := []struct {
		name string
		body string
	}{
		{"不是 JSON", "enabled = true\n"},
		{"顶层不是对象", "[1,2,3]\n"},
		{"没有那个键", "{ \"schema\": 1 }\n"},
		{"值不是布尔", "{ \"enabled\": \"yes\" }\n"},
	}
	for _, tc := range cases {
		dir := t.TempDir()
		writeFlagFile(t, dir, "rules.json", tc.body)
		spec := &ClientEnableSpec{Kind: EnableJSONBool, Path: "rules.json", Field: "enabled"}
		if _, err := SetClientFlag(dir, spec, true); err == nil {
			t.Errorf("%s：本该拒绝，却写成功了", tc.name)
		}
		// 拒绝必须留下原文件（改写失败却把文件写坏是最坏的一种）。
		got, err := os.ReadFile(filepath.Join(dir, "rules.json"))
		if err != nil || string(got) != tc.body {
			t.Errorf("%s：拒绝之后原文件被改了或没了：%q err=%v", tc.name, got, err)
		}
	}
}

func TestReadJSONFlagRoundTripAndErrors(t *testing.T) {
	dir := t.TempDir()
	writeFlagFile(t, dir, "rules.json", rulesJSON)
	spec := &ClientEnableSpec{Kind: EnableJSONBool, Path: "rules.json", Field: "enabled"}
	if v, err := GetClientFlag(dir, spec); err != nil || v {
		t.Fatalf("初值读错：%v %v（rules.json 顶层 enabled 是 false）", v, err)
	}
	if _, err := GetClientFlag(dir, &ClientEnableSpec{Kind: EnableJSONBool, Path: "nope.json", Field: "enabled"}); err == nil {
		t.Error("文件不存在本该报错，不能返回一个猜的默认值")
	}
}

func TestSetClientFlagRoundTripLeavesNoTempFile(t *testing.T) {
	dir := t.TempDir()
	writeFlagFile(t, dir, "rules.json", rulesJSON)
	spec := &ClientEnableSpec{Kind: EnableJSONBool, Path: "rules.json", Field: "enabled"}
	changed, err := SetClientFlag(dir, spec, true)
	if err != nil || !changed {
		t.Fatalf("第一次改写应该成功且 changed=true：%v %v", changed, err)
	}
	v, err := GetClientFlag(dir, spec)
	if err != nil || !v {
		t.Fatalf("写回来的值不对：%v %v", v, err)
	}
	// 同一个值再写一次：一个字节都不动。
	changed, err = SetClientFlag(dir, spec, true)
	if err != nil || changed {
		t.Errorf("重复写同一个值应该 changed=false（多一次 mtime 就多一次插件重载）：%v %v", changed, err)
	}
	entries, err := os.ReadDir(dir)
	if err != nil {
		t.Fatal(err)
	}
	if len(entries) != 1 || entries[0].Name() != "rules.json" {
		t.Errorf("原子写留下了残骸：%v", namesOf(entries))
	}
}

func TestSetINIBoolTouchesOnlyTheDigit(t *testing.T) {
	body := "; 中文注释\nfix_layout = 1\nfix_gate=1   \n\n[other]\nfix_slots = 0\n"
	next, err := setINIBool([]byte(body), "fix_slots", true)
	if err != nil {
		t.Fatal(err)
	}
	got := string(next)
	if !strings.Contains(got, "fix_slots = 1") {
		t.Fatalf("没改成 1：%s", got)
	}
	if !strings.Contains(got, "; 中文注释") || !strings.Contains(got, "fix_layout = 1") ||
		!strings.Contains(got, "fix_gate=1   ") || !strings.Contains(got, "[other]") {
		t.Errorf("其它行被动过了：%s", got)
	}
	// 只准动一个字符。
	if len(next) != len(body) {
		t.Errorf("字节数变了：%d vs %d", len(next), len(body))
	}
	if v, err := readINIBool(next, "fix_gate"); err != nil || !v {
		t.Errorf("另一个键被读坏了：%v %v", v, err)
	}
}

func TestINIFlagRefusesUnknownOrForeignValue(t *testing.T) {
	dir := t.TempDir()
	writeFlagFile(t, dir, "x.ini", "a = 1\nb = maybe\n")
	for _, field := range []string{"missing", "b"} {
		spec := &ClientEnableSpec{Kind: EnableINIZero, Path: "x.ini", Field: field}
		if _, err := SetClientFlag(dir, spec, false); err == nil {
			t.Errorf("键 %q：本该拒绝（没有这个键 / 值不是 0-1），却写成功了", field)
		}
	}
	got, _ := os.ReadFile(filepath.Join(dir, "x.ini"))
	if string(got) != "a = 1\nb = maybe\n" {
		t.Errorf("两次拒绝之间原文件被改了：%q", got)
	}
}

func TestFlagSpecValidateRejectsEscapingClientDir(t *testing.T) {
	for _, p := range []string{"", "../outside.json", "C:/x.json", "/abs.json", "a\\b.json"} {
		spec := &ClientEnableSpec{Kind: EnableJSONBool, Path: p, Field: "enabled"}
		if err := spec.Validate(); err == nil {
			t.Errorf("路径 %q 本该被拒（清单不许越过客户端根或带盘符/反斜杠）", p)
		}
	}
	if err := (&ClientEnableSpec{Kind: "registry", Path: "a.json", Field: "x"}).Validate(); err == nil {
		t.Error("未知 kind 本该被拒")
	}
	if err := (&ClientEnableSpec{Kind: EnableJSONBool, Path: "a.json", Field: " "}).Validate(); err == nil {
		t.Error("空 field 本该被拒")
	}
}

func namesOf(entries []os.DirEntry) []string {
	out := make([]string, 0, len(entries))
	for _, e := range entries {
		out = append(out, e.Name())
	}
	return out
}
