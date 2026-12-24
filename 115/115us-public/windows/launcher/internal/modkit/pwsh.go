package modkit

import (
	"bytes"
	"context"
	"fmt"
	"io"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"time"

	"dfolauncher/internal/proc"
)

// FindPwsh 定位 PowerShell 7+（modkit 的 script 步骤只认 pwsh，不用 Windows
// 内置的 5.1——包内 .NET 10 程序集在旧运行时上加载不了）。
// 顺序：PATH → 客户端工作区旁的便携版 tools\pwsh7（与 go/redis 同一套管理方式）。
func FindPwsh(client string) string {
	if p, err := exec.LookPath("pwsh.exe"); err == nil {
		return p
	}
	abs, err := filepath.Abs(client)
	if err != nil {
		abs = client
	}
	dir := filepath.Dir(abs)
	for _, cand := range []string{
		filepath.Join(dir, "tools", "pwsh7", "pwsh.exe"),
		filepath.Join(filepath.Dir(dir), "tools", "pwsh7", "pwsh.exe"),
	} {
		if st, err := os.Stat(cand); err == nil && !st.IsDir() {
			return cand
		}
	}
	return ""
}

// runPwsh 执行一次 pwsh：隐藏窗口、流式逐行转发输出、超时可控。
// 返回完整输出（供审计）；退出码非 0 一律按失败处理（包脚本的"冲突即中止"
// 语义就体现在退出码上）。
func runPwsh(ctx context.Context, pwsh, dir string, args []string, emit func(string), timeout time.Duration) (string, error) {
	ctx, cancel := context.WithTimeout(ctx, timeout)
	defer cancel()
	// 用 proc.CommandContext 而不是裸 exec：它会把子进程的窗口隐藏起来。
	// 本函数上文就写着「隐藏窗口」，但裸 exec 在 Windows 上会给控制台程序新建一个
	// 黑框 —— 启动器里跑打包脚本时玩家会看到一闪而过的命令行窗口
	//（internal/proc 的 TestConsoleSpawnsAreHidden 就是钉这个的守门测试）。
	cmd := proc.CommandContext(ctx, pwsh, args...)
	cmd.Dir = dir
	pr, pw, err := os.Pipe()
	if err != nil {
		return "", err
	}
	cmd.Stdout = pw
	cmd.Stderr = pw // 同一写端，stdout/stderr 交织进入同一读取流
	var all bytes.Buffer
	if err := cmd.Start(); err != nil {
		pr.Close()
		pw.Close()
		return "", err
	}
	pw.Close() // 父进程写端关闭；读取流在子进程退出后自然到 EOF
	done := make(chan struct{})
	go func() {
		defer close(done)
		r := &lineReader{r: pr}
		for {
			line, ok := r.next()
			if !ok {
				break
			}
			all.WriteString(line)
			all.WriteByte('\n')
			if emit != nil && strings.TrimSpace(line) != "" {
				emit(line)
			}
		}
	}()
	waitErr := cmd.Wait()
	<-done
	pr.Close()
	if waitErr != nil {
		if ctx.Err() == context.DeadlineExceeded {
			return all.String(), fmt.Errorf("超时（>%s）", timeout)
		}
		return all.String(), fmt.Errorf("%w；输出末尾：%s", waitErr, tail(all.String(), 400))
	}
	return all.String(), nil
}

// lineReader 兼容 \r\n 与 \n，逐行吐出。
type lineReader struct {
	r    io.Reader
	rest []byte
}

func (l *lineReader) next() (string, bool) {
	for {
		if i := bytes.IndexByte(l.rest, '\n'); i >= 0 {
			line := string(l.rest[:i])
			l.rest = l.rest[i+1:]
			return strings.TrimSuffix(line, "\r"), true
		}
		buf := make([]byte, 4096)
		n, err := l.r.Read(buf)
		if n > 0 {
			l.rest = append(l.rest, buf[:n]...)
			continue
		}
		if err != nil {
			if len(l.rest) > 0 {
				line := string(l.rest)
				l.rest = nil
				return strings.TrimSuffix(line, "\r"), true
			}
			return "", false
		}
	}
}

func tail(s string, n int) string {
	if len(s) <= n {
		return strings.TrimSpace(s)
	}
	return strings.TrimSpace(s[len(s)-n:])
}
