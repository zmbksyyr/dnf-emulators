package channelrefresh

import (
	"encoding/binary"
	"fmt"
	"io"
	"net"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

func TestScriptDelayResolution(t *testing.T) {
	t.Setenv("DFO_CHANNEL_SCRIPT_DELAY_MS", "")
	if got := scriptDelay(Config{ScriptDelayMs: 45000}); got != 45*time.Second {
		t.Fatalf("配置延迟未生效：%v", got)
	}

	t.Setenv("DFO_CHANNEL_SCRIPT_DELAY_MS", "1200")
	if got := scriptDelay(Config{ScriptDelayMs: 45000}); got != 1200*time.Millisecond {
		t.Fatalf("环境变量应覆盖配置：%v", got)
	}

	t.Setenv("DFO_CHANNEL_SCRIPT_DELAY_MS", "not-a-number")
	if got := scriptDelay(Config{ScriptDelayMs: 45000}); got != 45*time.Second {
		t.Fatalf("非法环境变量应回落到配置：%v", got)
	}

	t.Setenv("DFO_CHANNEL_SCRIPT_DELAY_MS", "-5")
	if got := scriptDelay(Config{}); got != 0 {
		t.Fatalf("负值应夹到 0：%v", got)
	}

	t.Setenv("DFO_CHANNEL_SCRIPT_DELAY_MS", "999999")
	if got := scriptDelay(Config{}); got != maxScriptDelayMs*time.Millisecond {
		t.Fatalf("超上限应夹到 %d：%v", maxScriptDelayMs, got)
	}
}

func TestLoadScriptDelay(t *testing.T) {
	path := filepath.Join(t.TempDir(), "channel.local35.json")
	base := `{"Listen":"127.0.0.1:0","ServerKey":"k","SourceSHA256":"` +
		strings.Repeat("a", 64) +
		`","MaxUsers":1,"Channels":[{"ID":6,"Name":"LAN 6"}],"ScriptDelayMs":%d}`

	for _, ms := range []int{0, 45000, maxScriptDelayMs} {
		if err := os.WriteFile(path, []byte(fmt.Sprintf(base, ms)), 0o644); err != nil {
			t.Fatal(err)
		}
		c, err := Load(path)
		if err != nil {
			t.Fatalf("延迟 %d 应被接受：%v", ms, err)
		}
		if c.ScriptDelayMs != ms {
			t.Fatalf("延迟未读入：得到 %d，期望 %d", c.ScriptDelayMs, ms)
		}
	}

	for _, ms := range []int{-1, maxScriptDelayMs + 1} {
		if err := os.WriteFile(path, []byte(fmt.Sprintf(base, ms)), 0o644); err != nil {
			t.Fatal(err)
		}
		if _, err := Load(path); err == nil {
			t.Fatalf("延迟 %d 应被拒绝", ms)
		}
	}
}

// 延迟只挂在脚本请求（id 9）上：同一条连接里先取脚本再取目录，目录回应不得
// 被拖慢；参考组把延迟设为 0，确认关闭态与改动前一样即时。
func TestScriptDelayOnlyAffectsScriptRequest(t *testing.T) {
	c := Config{Listen: "127.0.0.1:0", ServerKey: "k", ServerID: 1, MaxUsers: 1,
		Channels: []Channel{{ID: 6, Name: "LAN 6", Type: 3, Area: "[none]", SourceValues: make([]int32, 11)}}}
	directory, err := c.Directory(map[uint32]ChannelEndpoint{6: {ID: 6, Host: "127.0.0.1", Port: 7002}})
	if err != nil {
		t.Fatal(err)
	}

	measure := func(delay time.Duration) (script, dir time.Duration) {
		server, client := net.Pipe()
		defer client.Close()
		done := make(chan error, 1)
		go func() { defer server.Close(); done <- handle(server, c.Script(), directory, delay) }()
		client.SetDeadline(time.Now().Add(5 * time.Second))
		send := func(id byte, body []byte) {
			t.Helper()
			h := make([]byte, 11)
			h[1] = id
			h[10] = 1
			binary.LittleEndian.PutUint32(h[2:], uint32(11+len(body)))
			if _, err := client.Write(append(h, body...)); err != nil {
				t.Fatal(err)
			}
		}
		recv := func(want byte) {
			t.Helper()
			h := make([]byte, 11)
			if _, err := io.ReadFull(client, h); err != nil {
				t.Fatal(err)
			}
			if h[1] != want {
				t.Fatalf("回应阶段 %d，期望 %d", h[1], want)
			}
			if _, err := io.CopyN(io.Discard, client, int64(binary.LittleEndian.Uint32(h[2:]))-11); err != nil {
				t.Fatal(err)
			}
		}
		send(11, make([]byte, 32))
		recv(12)
		start := time.Now()
		send(9, nil)
		recv(10)
		script = time.Since(start)
		start = time.Now()
		send(1, nil)
		recv(3)
		dir = time.Since(start)
		if err := <-done; err != nil {
			t.Fatal(err)
		}
		return script, dir
	}

	const delay = 300 * time.Millisecond
	script, dir := measure(delay)
	if script < delay-10*time.Millisecond {
		t.Fatalf("脚本回应应在 %v 之后才发，实测 %v", delay, script)
	}
	if dir > 100*time.Millisecond {
		t.Fatalf("目录回应不应被延迟拖慢，实测 %v", dir)
	}
	if s0, d0 := measure(0); s0 > 100*time.Millisecond || d0 > 100*time.Millisecond {
		t.Fatalf("关闭态应即时回应，实测脚本 %v / 目录 %v", s0, d0)
	}
}
