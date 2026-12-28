package update

import (
	"context"
	"crypto/sha256"
	"encoding/hex"
	"errors"
	"fmt"
	"io"
	"net/http"
	"os"
	"path/filepath"
	"strings"
	"time"

	"dfolauncher/internal/nethealth"
)

// Downloader 是支持 Range 断点续传的下载器。
type Downloader struct {
	Client   *http.Client
	Progress func(done, total int64) // 可为 nil
	// ProxyFallback 为真时，直连失败后用 Windows 系统代理重试一次：
	// Go 的 http 客户端只认环境变量代理，而玩家机器上往往只有系统代理可用，
	// 自更新取 exe、工具链取包都依赖这一层（与 update 链 downloadOnce 同一套兜底）。
	ProxyFallback bool
}

// NewDownloader 构造默认下载器（默认开启系统代理兜底）。
func NewDownloader() *Downloader {
	return &Downloader{Client: nethealth.Client(30 * time.Minute), ProxyFallback: true}
}

// Fetch 下载 url 到 destPath，并校验大小与 SHA256。
// 中间文件为 destPath+".part"：中断后重试自动续传（服务器支持 Range 时）。
func (d *Downloader) Fetch(ctx context.Context, url, destPath, wantSHA string, wantSize int64) error {
	part := destPath + ".part"

	var offset int64
	if st, err := os.Stat(part); err == nil {
		offset = st.Size()
	}

	req, err := http.NewRequestWithContext(ctx, http.MethodGet, url, nil)
	if err != nil {
		return err
	}
	if offset > 0 {
		req.Header.Set("Range", fmt.Sprintf("bytes=%d-", offset))
	}
	resp, err := d.Client.Do(req)
	if err != nil {
		// 直连失败：尝试 Windows 系统代理一次（与 update 链 downloadOnce 相同的兜底）。
		// 自更新与工具链取包的请求带 Range 头，代理重试沿用同一个 req，续传语义不变。
		if d.ProxyFallback {
			if proxyResp, proxyErr := ProxyFallbackDo(ctx, req, d.Client.Timeout); proxyErr == nil {
				resp = proxyResp
				err = nil
			} else if !errors.Is(proxyErr, ErrNoSystemProxy) {
				return fmt.Errorf("下载失败：%w（系统代理重试亦失败：%v）", err, proxyErr)
			}
		}
		if err != nil {
			return fmt.Errorf("下载失败：%w", err)
		}
	}
	defer resp.Body.Close()

	switch resp.StatusCode {
	case http.StatusPartialContent:
		// 续传：保留已下载部分
	case http.StatusOK:
		offset = 0 // 服务器忽略 Range：从头写
		if err := os.Remove(part); err != nil && !os.IsNotExist(err) {
			return err
		}
	case http.StatusRequestedRangeNotSatisfiable:
		_ = os.Remove(part)
		return fmt.Errorf("续传位置无效（已清理，请重试）")
	default:
		return fmt.Errorf("下载失败：HTTP %d", resp.StatusCode)
	}

	if err := os.MkdirAll(filepath.Dir(destPath), 0o755); err != nil {
		return err
	}
	f, err := os.OpenFile(part, os.O_CREATE|os.O_WRONLY|os.O_APPEND, 0o644)
	if err != nil {
		return err
	}

	total := wantSize
	if resp.ContentLength > 0 {
		total = offset + resp.ContentLength
	}
	done := offset
	buf := make([]byte, 256*1024)
	for {
		n, rerr := resp.Body.Read(buf)
		if n > 0 {
			if _, werr := f.Write(buf[:n]); werr != nil {
				_ = f.Close()
				return werr
			}
			done += int64(n)
			if d.Progress != nil {
				d.Progress(done, total)
			}
		}
		if rerr == io.EOF {
			break
		}
		if rerr != nil {
			_ = f.Close()
			return fmt.Errorf("下载中断（可重试续传）：%w", rerr)
		}
	}
	if err := f.Sync(); err != nil {
		_ = f.Close()
		return err
	}
	if err := f.Close(); err != nil {
		return err
	}

	if wantSize > 0 {
		st, err := os.Stat(part)
		if err != nil {
			return err
		}
		if st.Size() != wantSize {
			_ = os.Remove(part)
			return fmt.Errorf("下载文件大小不符（期望 %d 字节，实际 %d 字节）", wantSize, st.Size())
		}
	}
	if wantSHA != "" {
		sum, err := FileSHA256(part)
		if err != nil {
			return err
		}
		if !strings.EqualFold(sum, wantSHA) {
			_ = os.Remove(part)
			return fmt.Errorf("校验失败：文件哈希与清单不符\n  期望 %s\n  实际 %s", wantSHA, sum)
		}
	}
	return os.Rename(part, destPath)
}

// FileSHA256 计算文件 SHA256（十六进制小写）。
func FileSHA256(path string) (string, error) {
	f, err := os.Open(path)
	if err != nil {
		return "", err
	}
	defer f.Close()
	h := sha256.New()
	if _, err := io.Copy(h, f); err != nil {
		return "", err
	}
	return hex.EncodeToString(h.Sum(nil)), nil
}
