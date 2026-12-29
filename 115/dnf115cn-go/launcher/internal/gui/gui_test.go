//go:build windows

package gui

import "testing"

func TestStatusSymbol(t *testing.T) {
	cases := []struct {
		level Level
		want  string
	}{
		{LevelOK, "● "},
		{LevelWarn, "◐ "},
		{LevelError, "✕ "},
		{LevelNeutral, "○ "},
	}
	for _, c := range cases {
		if got := StatusSymbol(c.level); got != c.want {
			t.Errorf("StatusSymbol(%v)=%q want %q", c.level, got, c.want)
		}
	}
}

func TestDecorate(t *testing.T) {
	cases := []struct {
		text  string
		level Level
		want  string
	}{
		{"启动中…", LevelWarn, "◐ 启动中…"},
		{"已就绪", LevelOK, "● 已就绪"},
		{"启动失败", LevelError, "✕ 启动失败"},
		{"尚未启动", LevelNeutral, "○ 尚未启动"},
		{"", LevelOK, ""},
		{"● 已就绪", LevelOK, "● 已就绪"},
		{"◐ 启动中", LevelError, "◐ 启动中"},
		{"✕ 有意保留", LevelOK, "✕ 有意保留"},
		{"○ 原始", LevelWarn, "○ 原始"},
	}
	for _, c := range cases {
		if got := Decorate(c.text, c.level); got != c.want {
			t.Errorf("Decorate(%q,%v)=%q want %q", c.text, c.level, got, c.want)
		}
	}
}
