package clientlogin

import (
	"context"
	"crypto/rand"
	"crypto/sha256"
	"encoding/hex"
	"errors"
	"fmt"
	"io"
	"os"
	"os/exec"
	"path/filepath"
	"strconv"
	"strings"
	"syscall"
	"time"

	"golang.org/x/sys/windows"
)

const (
	dualEventEnv = "DFO115US_DUAL_READY_EVENT"
	dualPIDEnv   = "DFO115US_DUAL_PRIMARY_PID"
	dualBaseHash = "41fcf4d8036dbc8d88308fd32acf74f16bdda4b0c2d0f6c5a8677e72a19cca1f"
)

// Set by the release build from the corresponding native component.
var dualProxyHash string

func matchesDualFile(path, want string) bool {
	if len(want) != sha256.Size*2 {
		return false
	}
	f, err := os.Open(path)
	if err != nil {
		return false
	}
	defer f.Close()
	info, err := f.Stat()
	if err != nil || !info.Mode().IsRegular() || info.Size() > 4<<20 {
		return false
	}
	h := sha256.New()
	_, err = io.Copy(h, io.LimitReader(f, 4<<20|1))
	return err == nil && hex.EncodeToString(h.Sum(nil)) == want
}

func dualComponentInstalled(clientPath string) bool {
	dir := filepath.Dir(clientPath)
	return clientPath != "" && matchesDualFile(filepath.Join(dir, "dinput8.dll"), dualProxyHash) &&
		matchesDualFile(filepath.Join(dir, "DFODualBase.dll"), dualBaseHash)
}

// DualComponentInstalled checks the client path of the primary game.
func (s *Service) DualComponentInstalled() bool {
	s.mu.Lock()
	defer s.mu.Unlock()
	return dualComponentInstalled(s.primaryPath)
}

// StartDualGame authenticates an existing account without changing the primary session.
func (s *Service) StartDualGame(ctx context.Context, username, password string) (int, error) {
	username = strings.TrimSpace(username)
	if username == "" || password == "" {
		return 0, errors.New("请输入双开账号和密码")
	}
	s.mu.Lock()
	if s.dualPending || processAlive(s.secondaryPID) {
		s.mu.Unlock()
		return 0, errors.New("第二个游戏窗口正在启动或已运行")
	}
	if !processAlive(s.lastGamePID) {
		s.mu.Unlock()
		return 0, errors.New("请先启动主账号的游戏窗口")
	}
	if strings.EqualFold(username, s.primaryAccount) || (s.lastLogin != nil && strings.EqualFold(username, s.lastLogin.Username)) {
		s.mu.Unlock()
		return 0, errors.New("双开请使用与主账号不同的账号")
	}
	cfg, epoch, primaryPID := s.cfg, s.authEpoch, s.lastGamePID
	path, err := ProbeClient(cfg, s.exeDir)
	if err != nil {
		s.mu.Unlock()
		return 0, err
	}
	if !strings.EqualFold(path, s.primaryPath) || cfg.EffectiveServerAddr() != s.primaryServer || cfg.GamePort != s.primaryGamePort {
		s.mu.Unlock()
		return 0, errors.New("游戏目录或服务器已切换，请重新启动主账号的游戏窗口")
	}
	if !dualComponentInstalled(path) {
		s.mu.Unlock()
		return 0, errors.New("当前客户端未安装兼容的双开组件")
	}
	s.dualPending = true
	s.mu.Unlock()
	defer func() {
		s.mu.Lock()
		s.dualPending = false
		s.mu.Unlock()
	}()

	api, err := NewAPIClient(cfg.EffectiveServerAddr())
	if err != nil {
		return 0, err
	}
	authCtx, cancel := context.WithTimeout(ctx, 12*time.Second)
	defer cancel()
	res, err := api.LoginExisting(authCtx, username, password)
	if err != nil {
		return 0, err
	}
	decoded, err := hex.DecodeString(res.Ticket)
	if res.AutoRegistered || !strings.EqualFold(res.Username, username) || err != nil || len(decoded) != 16 {
		return 0, errors.New("服务器未返回有效的双开账号游戏票据")
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	if s.authEpoch != epoch || s.cfg.ClientPath != cfg.ClientPath || s.cfg.GamePort != cfg.GamePort ||
		s.cfg.EffectiveServerAddr() != cfg.EffectiveServerAddr() || !processAlive(primaryPID) {
		return 0, errors.New("验证期间主游戏已关闭或设置已变更，请重试")
	}
	payload, err := GamePayload(cfg, res.Username, res.Ticket)
	if err != nil {
		return 0, err
	}
	if !dualComponentInstalled(path) {
		return 0, errors.New("双开组件在验证期间发生变化，请重新启动主账号的游戏窗口")
	}
	pid, err := launchDualGame(path, payload, primaryPID)
	if err != nil {
		return 0, err
	}
	s.secondaryPID = pid
	return pid, nil
}

// The component signals this launch's event when the second instance is ready to start.
func launchDualGame(path, payload string, primaryPID int) (int, error) {
	var nonce [16]byte
	if _, err := rand.Read(nonce[:]); err != nil {
		return 0, err
	}
	eventName := `Local\DFO115US-Dual-` + hex.EncodeToString(nonce[:])
	name, err := windows.UTF16PtrFromString(eventName)
	if err != nil {
		return 0, err
	}
	event, err := windows.CreateEvent(nil, 1, 0, name)
	if event != 0 {
		defer windows.CloseHandle(event)
	}
	if err != nil {
		return 0, fmt.Errorf("无法准备双开启动：%w", err)
	}
	cmd := exec.Command(path, payload)
	cmd.Dir = filepath.Dir(path)
	cmd.Env = append(primaryGameEnv(cmd.Environ()), dualEventEnv+"="+eventName, dualPIDEnv+"="+strconv.Itoa(primaryPID))
	cmd.SysProcAttr = &syscall.SysProcAttr{CreationFlags: syscall.CREATE_NEW_PROCESS_GROUP}
	// The primary window owns the shared index; leave it untouched here.
	if err := cmd.Start(); err != nil {
		return 0, fmt.Errorf("启动第二个 DFO.exe 失败：%w", err)
	}
	pid := cmd.Process.Pid
	defer cmd.Process.Release()
	for i := 0; i < 60 && processAlive(pid); i++ {
		state, err := windows.WaitForSingleObject(event, 100)
		if err != nil {
			break
		}
		if state == windows.WAIT_OBJECT_0 && processAlive(pid) {
			return pid, nil
		}
	}
	_ = cmd.Process.Kill()
	return 0, errors.New("第二个游戏窗口未能启动：双开组件未就绪或客户端已退出")
}

func primaryGameEnv(env []string) []string {
	clean := make([]string, 0, len(env))
	for _, entry := range env {
		key, _, _ := strings.Cut(entry, "=")
		if !strings.EqualFold(key, dualEventEnv) && !strings.EqualFold(key, dualPIDEnv) {
			clean = append(clean, entry)
		}
	}
	return clean
}
