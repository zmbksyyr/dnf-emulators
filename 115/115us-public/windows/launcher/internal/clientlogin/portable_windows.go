package clientlogin

import (
	"context"
	"crypto/rand"
	"encoding/hex"
	"errors"
	"fmt"
	"golang.org/x/sys/windows"
	"net"
	"os"
	"os/exec"
	"path/filepath"
	"strconv"
	"sync"
	"time"
	"unsafe"
)

var preparing sync.Mutex

func protectLocal(input []byte, save bool) ([]byte, error) {
	if len(input) == 0 {
		return nil, errors.New("单机账号文件为空")
	}
	in := windows.DataBlob{Size: uint32(len(input)), Data: &input[0]}
	var out windows.DataBlob
	var err error
	if save {
		err = windows.CryptProtectData(&in, nil, nil, 0, nil, 1, &out)
	} else {
		err = windows.CryptUnprotectData(&in, nil, nil, 0, nil, 1, &out)
	}
	if err != nil {
		return nil, err
	}
	defer windows.LocalFree(windows.Handle(unsafe.Pointer(out.Data)))
	return append([]byte(nil), unsafe.Slice(out.Data, out.Size)...), nil
}
func localPlayer(path string) (string, error) {
	buf, err := os.ReadFile(path)
	if errors.Is(err, os.ErrNotExist) {
		key := make([]byte, 16)
		if _, err = rand.Read(key); err != nil {
			return "", err
		}
		buf, err = protectLocal(key, true)
		if err != nil {
			return "", err
		}
		f, err := os.OpenFile(path, os.O_WRONLY|os.O_CREATE|os.O_EXCL, 0600)
		if err != nil {
			return "", err
		}
		_, err = f.Write(buf)
		cerr := f.Close()
		if err != nil {
			return "", err
		}
		if cerr != nil {
			return "", cerr
		}
	} else if err != nil {
		return "", err
	}
	key, err := protectLocal(buf, false)
	if err != nil {
		return "", err
	}
	return hex.EncodeToString(key), nil
}
func localReady(root string) bool {
	session := readDesk(root)
	if session.State != "ready" {
		return false
	}
	for _, addr := range []string{
		"127.0.0.1:5051", "127.0.0.1:5052",
		"127.0.0.1:" + strconv.Itoa(session.Channel), "127.0.0.2:7101",
	} {
		c, e := net.DialTimeout("tcp4", addr, 300*time.Millisecond)
		if e != nil {
			return false
		}
		c.Close()
	}
	return true
}
func (s *Service) QuickLocal() (*LoginResult, error) {
	if !preparing.TryLock() {
		return nil, errors.New("正在准备单机服务，请稍候")
	}
	defer preparing.Unlock()
	cfg, _ := s.Snapshot()
	if !cfg.LocalDebug || cfg.EffectiveServerAddr() != "http://127.0.0.1:5051" {
		return nil, errors.New("请先切换至单机模式")
	}
	if _, err := ProbeClient(cfg, s.exeDir); err != nil {
		return nil, err
	}
	if !localReady(s.exeDir) {
		desk := filepath.Join(s.exeDir, "..", "工作台", "115US工作台.exe")
		if _, err := os.Stat(desk); err != nil {
			return nil, errors.New("未找到同级工作台，请将完整套件解压到同一目录")
		}
		var done chan error
		if readDesk(s.exeDir).State == "" {
			cmd := exec.Command(desk, "--local")
			cmd.Dir = filepath.Dir(desk)
			if err := cmd.Start(); err != nil {
				return nil, err
			}
			done = make(chan error, 1)
			go func() { done <- cmd.Wait() }()
		}
		until := time.Now().Add(7 * time.Minute)
		for !localReady(s.exeDir) {
			state := readDesk(s.exeDir).State
			if state == "" && done == nil {
				return nil, errors.New("单机工作台已关闭")
			}
			if state == "failed" {
				return nil, errors.New("单机启动失败，请检查单机窗口并关闭后重试")
			}
			if time.Now().After(until) {
				return nil, errors.New("单机启动超时，请查看本地工作台")
			}
			select {
			case err := <-done:
				if err != nil {
					return nil, fmt.Errorf("单机启动失败 %w", err)
				}
				if readDesk(s.exeDir).State == "" {
					return nil, errors.New("单机工作台已关闭")
				}
				done = nil
			case <-time.After(2 * time.Second):
			}
		}
	}
	password, err := localPlayer(filepath.Join(s.exeDir, "player.dpapi"))
	if err != nil {
		return nil, fmt.Errorf("读取单机账号失败 %w", err)
	}
	return s.login(context.Background(), "local115", password, false, true)
}
