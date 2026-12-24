// Package logbus 是启动器的日志总线：
// 汇聚启动器自身日志与后续子进程输出，推送到 UI 日志面板并落盘。
//
// 设计文档参考：§5.3（logbus）、§11.4（日志管道）。
package logbus

import (
	"fmt"
	"os"
	"path/filepath"
	"sync"
	"time"
)

// Line 是一条日志记录。
type Line struct {
	Time  string `json:"time"`  // HH:MM:SS
	Level string `json:"level"` // info | warn | error | ok
	Text  string `json:"text"`
	// Action / ActionText 让某一条日志自带"就地修复"按钮：界面按 Action 找到对应动作渲染。
	// 例：数据库账号密码不一致 → Action="resetPgPassword"、ActionText="重置密码"。
	// 这样玩家不必自己去找解决方案 —— 错误旁边就是修复入口（2026-09-23 玩家反馈）。
	Action     string `json:"action,omitempty"`
	ActionText string `json:"action_text,omitempty"`
}

// Bus 是线程安全的日志总线。
type Bus struct {
	mu    sync.Mutex
	lines []Line
	max   int
	sink  func(Line)
	file  *os.File
}

// New 创建总线；maxLines 是内存中保留的最大行数（环形）。
func New(maxLines int) *Bus {
	if maxLines <= 0 {
		maxLines = 2000
	}
	return &Bus{max: maxLines}
}

// SetSink 注册推送回调（通常是 appui 的事件通道）。可为 nil。
func (b *Bus) SetSink(f func(Line)) {
	b.mu.Lock()
	b.sink = f
	b.mu.Unlock()
	// 补发历史，保证 UI 打开后能看到启动早期日志
	if f != nil {
		for _, l := range b.Snapshot() {
			f(l)
		}
	}
}

// OpenFile 打开当天日志文件（失败不返回错误，只影响落盘）。
func (b *Bus) OpenFile(dir string) error {
	if err := os.MkdirAll(dir, 0o755); err != nil {
		return err
	}
	name := "launcher-" + time.Now().Format("20060102") + ".log"
	f, err := os.OpenFile(filepath.Join(dir, name), os.O_CREATE|os.O_WRONLY|os.O_APPEND, 0o644)
	if err != nil {
		return err
	}
	b.mu.Lock()
	b.file = f
	b.mu.Unlock()
	return nil
}

// Close 关闭日志文件。
func (b *Bus) Close() {
	b.mu.Lock()
	defer b.mu.Unlock()
	if b.file != nil {
		_ = b.file.Close()
		b.file = nil
	}
}

// Snapshot 返回当前内存中的日志副本。
func (b *Bus) Snapshot() []Line {
	b.mu.Lock()
	defer b.mu.Unlock()
	out := make([]Line, len(b.lines))
	copy(out, b.lines)
	return out
}

func (b *Bus) append(level, text string) {
	b.push(Line{Level: level, Text: text})
}

// push 写入一行日志（补时间戳，落盘并推送给界面）。
func (b *Bus) push(l Line) {
	l.Time = time.Now().Format("15:04:05")
	b.mu.Lock()
	b.lines = append(b.lines, l)
	if len(b.lines) > b.max {
		b.lines = b.lines[len(b.lines)-b.max:]
	}
	sink := b.sink
	f := b.file
	b.mu.Unlock()

	if f != nil {
		_, _ = fmt.Fprintf(f, "[%s] %-5s %s\n", l.Time, l.Level, l.Text)
	}
	if sink != nil {
		sink(l)
	}
}

// Info 记录普通信息。
func (b *Bus) Info(format string, args ...any) { b.append("info", fmt.Sprintf(format, args...)) }

// OK 记录成功信息。
func (b *Bus) OK(format string, args ...any) { b.append("ok", fmt.Sprintf(format, args...)) }

// Warn 记录警告。
func (b *Bus) Warn(format string, args ...any) { b.append("warn", fmt.Sprintf(format, args...)) }

// Error 记录错误。
func (b *Bus) Error(format string, args ...any) { b.append("error", fmt.Sprintf(format, args...)) }

// ErrorAction 记录一条错误，并给它挂一个"就地修复"按钮。
//
// action 是界面约定的动作 id（例如 "resetPgPassword"），actionText 是按钮文案。
// 用途：某些错误有明确的、启动器自己就能做的修复动作，直接在错误旁边给出入口，
// 比让玩家自己去找（或截图来问）快得多。
func (b *Bus) ErrorAction(action, actionText, format string, args ...any) {
	b.push(Line{
		Level:      "error",
		Text:       fmt.Sprintf(format, args...),
		Action:     action,
		ActionText: actionText,
	})
}
