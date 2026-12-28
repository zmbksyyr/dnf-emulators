package autofire

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func TestParseKey(t *testing.T) {
	cases := []struct {
		in   string
		want uint16
		ok   bool
	}{
		{"X", 0x58, true},
		{"x", 0x58, true},
		{"5", 0x35, true},
		{"F10", 0x79, true},
		{"f1", 0x70, true},
		{"VK_SPACE", 0x20, true},
		{"SCROLL", 0x91, true},
		{"NUM3", 0x63, true},
		{"0x58", 0x58, true},
		{"RIGHT", 0x27, true},
		{"", 0, false},
		{"ZZZ", 0, false},
		{"F99", 0, false},
	}
	for _, c := range cases {
		got, err := ParseKey(c.in)
		if c.ok {
			if err != nil || got != c.want {
				t.Errorf("ParseKey(%q) = (%#x, %v)，期望 %#x", c.in, got, err, c.want)
			}
			continue
		}
		if err == nil {
			t.Errorf("ParseKey(%q) 期望报错，实际得到 %#x", c.in, got)
		}
	}
}

func TestKeyName(t *testing.T) {
	if got := KeyName(0x79); got != "F10" {
		t.Errorf("KeyName(0x79) = %q，期望 F10", got)
	}
	if got := KeyName(0x58); got != "X" {
		t.Errorf("KeyName(0x58) = %q，期望 X", got)
	}
	if got := KeyName(0x63); got != "NUM3" {
		t.Errorf("KeyName(0x63) = %q，期望 NUM3", got)
	}
}

func TestKeyOptionsNoDuplicateValues(t *testing.T) {
	seen := map[string]bool{}
	for _, o := range KeyOptions() {
		if o.Value == "" || o.Name == "" {
			t.Fatalf("空选项：%+v", o)
		}
		if seen[o.Value] {
			t.Errorf("重复的键选项：%s", o.Value)
		}
		seen[o.Value] = true
		if _, err := ParseKey(o.Value); err != nil {
			t.Errorf("选项 %q 无法解析：%v", o.Value, err)
		}
	}
}

func TestNormalizeRapid(t *testing.T) {
	c := Config{Entries: []Entry{{Type: "weird", Key: "x", IntervalMs: 2, HoldMs: 999, Enabled: true}}}
	c.normalize()
	e := c.Entries[0]
	if e.Type != TypeRapid {
		t.Errorf("未知类型应回退 rapid，实际 %q", e.Type)
	}
	if e.Key != "X" {
		t.Errorf("键名未大写：%q", e.Key)
	}
	if e.IntervalMs != defaultRapidInterval {
		t.Errorf("间隔过小应回到默认 %d，实际 %d", defaultRapidInterval, e.IntervalMs)
	}
	if e.HoldMs > e.IntervalMs {
		t.Errorf("按住时长不应大于间隔：%d > %d", e.HoldMs, e.IntervalMs)
	}
	if len(c.Targets) == 0 {
		t.Error("目标进程不应为空")
	}
	if c.Hotkey != DefaultHotkey {
		t.Errorf("空的总开关热键应回填默认值 %s，实际 %q", DefaultHotkey, c.Hotkey)
	}
	if c.Entries == nil {
		t.Error("条目列表不应为 nil")
	}
}

func TestNormalizeCombo(t *testing.T) {
	c := Config{Entries: []Entry{{
		Type:    TypeCombo,
		Trigger: " f1 ",
		Steps: []Step{
			{Key: "right", HoldMs: 0, GapMs: -5},
			{Key: "right", HoldMs: 900, GapMs: 5000},
			{Key: "z"},
		},
		Enabled: true,
	}}}
	c.normalize()
	e := c.Entries[0]
	if e.Trigger != "F1" {
		t.Errorf("触发键未规范化：%q", e.Trigger)
	}
	if e.Steps[0].Key != "RIGHT" {
		t.Errorf("步骤键名未大写：%q", e.Steps[0].Key)
	}
	if e.Steps[0].HoldMs != defaultStepHold {
		t.Errorf("按住过小应回到默认 %d，实际 %d", defaultStepHold, e.Steps[0].HoldMs)
	}
	if e.Steps[0].GapMs != 0 {
		t.Errorf("负间隔应归零，实际 %d", e.Steps[0].GapMs)
	}
	if e.Steps[1].HoldMs > 500 {
		t.Errorf("按住应封顶 500，实际 %d", e.Steps[1].HoldMs)
	}
	if e.Steps[1].GapMs > 1000 {
		t.Errorf("间隔应封顶 1000，实际 %d", e.Steps[1].GapMs)
	}
}

func TestValidate(t *testing.T) {
	good := Config{
		Hotkey: "F10",
		Entries: []Entry{
			{Type: TypeRapid, Key: "X", Enabled: true},
			{Type: TypeCombo, Trigger: "F1", Steps: []Step{{Key: "RIGHT"}, {Key: "RIGHT"}, {Key: "Z"}}, Enabled: true},
		},
	}
	if err := good.Validate(); err != nil {
		t.Fatalf("合法配置被拒绝：%v", err)
	}

	bad := []struct {
		name string
		cfg  Config
	}{
		{"连发键不可解析", Config{Hotkey: "F10", Entries: []Entry{{Type: TypeRapid, Key: "ZZZ", Enabled: true}}}},
		{"连发键与总开关同键", Config{Hotkey: "X", Entries: []Entry{{Type: TypeRapid, Key: "X", Enabled: true}}}},
		{"连招缺触发键", Config{Hotkey: "F10", Entries: []Entry{{Type: TypeCombo, Steps: []Step{{Key: "Z"}}, Enabled: true}}}},
		{"连招触发键与总开关同键", Config{Hotkey: "F10", Entries: []Entry{{Type: TypeCombo, Trigger: "F10", Steps: []Step{{Key: "Z"}}, Enabled: true}}}},
		{"连招没有步骤", Config{Hotkey: "F10", Entries: []Entry{{Type: TypeCombo, Trigger: "F1", Enabled: true}}}},
		{"连招步骤键不可解析", Config{Hotkey: "F10", Entries: []Entry{{Type: TypeCombo, Trigger: "F1", Steps: []Step{{Key: "ZZZ"}}, Enabled: true}}}},
		{"触发键与连发键打架", Config{Hotkey: "F10", Entries: []Entry{
			{Type: TypeRapid, Key: "Q", Enabled: true},
			{Type: TypeCombo, Trigger: "Q", Steps: []Step{{Key: "Z"}}, Enabled: true},
		}}},
		{"总开关热键不可解析", Config{Hotkey: "", Entries: []Entry{}}},
	}
	for _, c := range bad {
		if err := c.cfg.Validate(); err == nil {
			t.Errorf("%s：应当被拒绝", c.name)
		}
	}

	off := Config{Hotkey: "F10", Entries: []Entry{{Type: TypeRapid, Key: "ZZZ", Enabled: false}}}
	if err := off.Validate(); err != nil {
		t.Errorf("未启用的条目不应导致校验失败：%v", err)
	}
}

func TestSaveLoadRoundTrip(t *testing.T) {
	root := t.TempDir()
	cfg := Config{
		Enabled: true,
		Targets: []string{"dfo.exe"},
		Entries: []Entry{
			{Type: TypeRapid, Key: "x", IntervalMs: 30, HoldMs: 15, Enabled: true},
			{Type: TypeCombo, Trigger: "f1", Steps: []Step{{Key: "a", HoldMs: 25, GapMs: 20}, {Key: "d"}, {Key: "f"}}, Enabled: true},
		},
	}
	if err := Save(root, cfg); err != nil {
		t.Fatal(err)
	}
	got, err := Load(root)
	if err != nil {
		t.Fatal(err)
	}
	if !got.Enabled || len(got.Entries) != 2 {
		t.Fatalf("往返读取不符：%+v", got)
	}
	if got.Entries[0].Type != TypeRapid || got.Entries[0].Key != "X" {
		t.Errorf("连发条目不符：%+v", got.Entries[0])
	}
	combo := got.Entries[1]
	if combo.Type != TypeCombo || combo.Trigger != "F1" || len(combo.Steps) != 3 || combo.Steps[0].Key != "A" {
		t.Errorf("连招条目不符：%+v", combo)
	}

	// 设置文件里的其它字段必须原样保留（设计文档 §9「配置无损」）
	p := filepath.Join(root, "launcher.settings.json")
	if err := os.WriteFile(p, []byte(`{"keepme":{"a":1},"autofire":{"enabled":false}}`), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := Save(root, got); err != nil {
		t.Fatal(err)
	}
	after, err := os.ReadFile(p)
	if err != nil {
		t.Fatal(err)
	}
	if !strings.Contains(string(after), "keepme") {
		t.Errorf("保存后丢失了其它字段：%s", after)
	}
}

// 老配置（mode:"hold"/"toggle"、triggerKey）必须能继续读入，不会被当成非法值。
func TestLegacyConfigMigratesToRapid(t *testing.T) {
	root := t.TempDir()
	p := filepath.Join(root, "launcher.settings.json")
	legacy := `{"autofire":{"enabled":true,"hotkey":"F10","targets":["dfo.exe"],"entries":[` +
		`{"key":"x","mode":"hold","intervalMs":30,"holdMs":15,"enabled":true},` +
		`{"key":"a","mode":"toggle","triggerKey":"F11","intervalMs":30,"holdMs":15,"enabled":true}]}}`
	if err := os.WriteFile(p, []byte(legacy), 0o644); err != nil {
		t.Fatal(err)
	}
	cfg, err := Load(root)
	if err != nil {
		t.Fatalf("老配置应当能读入：%v", err)
	}
	if len(cfg.Entries) != 2 {
		t.Fatalf("条目数不符：%+v", cfg.Entries)
	}
	for i, e := range cfg.Entries {
		if e.Type != TypeRapid {
			t.Errorf("第 %d 条应迁移为 rapid，实际 %q", i+1, e.Type)
		}
	}
	if cfg.Entries[0].Key != "X" {
		t.Errorf("连发键未保留：%+v", cfg.Entries[0])
	}
	if err := cfg.Validate(); err != nil {
		t.Errorf("迁移后的配置应当合法：%v", err)
	}
}

func TestLoadDefaultsWhenMissing(t *testing.T) {
	cfg, err := Load(t.TempDir())
	if err != nil {
		t.Fatal(err)
	}
	if cfg.Enabled {
		t.Error("默认配置不应是启用状态")
	}
	if len(cfg.Entries) != 0 {
		t.Error("默认配置不应有连发条目")
	}
	if len(cfg.Targets) != 1 || cfg.Targets[0] != "dfo.exe" {
		t.Errorf("默认目标进程不符：%v", cfg.Targets)
	}
	if cfg.Hotkey != DefaultHotkey {
		t.Errorf("默认总开关热键不符：%q", cfg.Hotkey)
	}
}

func TestEntryLabel(t *testing.T) {
	if got := entryLabel(Entry{Type: TypeRapid, Key: "X"}); got != "X" {
		t.Errorf("连发标签不符：%q", got)
	}
	if got := entryLabel(Entry{Type: TypeCombo, Trigger: "F1"}); got != "F1" {
		t.Errorf("连招标签不符：%q", got)
	}
	if got := entryLabel(Entry{Type: TypeCombo}); got != "(连招)" {
		t.Errorf("缺触发键时应给占位名：%q", got)
	}
}
